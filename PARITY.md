# Parity

Cinder in C# has to behave exactly like the Python one. Two checks prove it:

1. the ported pytest suite (xUnit, see PORTING.md)
2. replaying the same scripted scenarios through both bots and diffing what came out

This file is about the second one.

## Pieces

| piece | where | what |
|---|---|---|
| scenarios | `parity/scenarios/NN_name.jsonl` | input: seed rows, fake replies, a timeline of events |
| recorder | `../cinder-ui/tests/parity/record.py` (Python repo, added files only) | runs a scenario through the real Python Cinder, writes a transcript |
| det helpers | `../cinder-ui/tests/parity/det.py` | virtual clock + event loop, seeded randomness, fakes |
| goldens | `parity/goldens/NN_name.json` | transcripts the Python bot wrote, committed |
| runner | `tools/Cinder.Parity` (`cinder-parity`) | runs the same scenario through C# Cinder, writes the same transcript shape |
| diff | `cinder-parity diff a.json b.json [N]` | first N differences with their path and context |
| vectors | `parity/vectors/py.json`, `parity/vectors/re.json` | dumped Python behaviour for the Py helpers (random, floats, % format, json, strings, every regex the test suite ran) |
| script | `scripts/parity.sh [prefix]` | records Python goldens fresh (twice, two hash seeds), runs C#, diffs. `parity.sh check [prefix]` skips recording and diffs C# against the committed goldens; `parity.sh record [prefix]` only records |

Nothing in `tests/parity` is named `test_*.py` or `conftest.py`, so pytest never collects any of it.

## Determinism

Everything that could differ between two runs is pinned. Both sides do exactly this:

- **Randomness is CPython's own Mersenne Twister.** C# `PyRandom` is a bit-exact port of `random.Random` (MT19937, `init_by_array` seeding, `random()`, `getrandbits`, `_randbelow`, `choice`, `shuffle`, `sample` with both of its branches, `randint`, `uniform`), checked against vectors from the venv's Python 3.14. The recorder does `random.seed(seed)` on the global instance, so even defaults bound at import time (`rng=random.random`) follow the seed. In C# every module gets the ONE shared `Platform.Random` (Python has one global instance and the call order between modules matters).
- **Secrets**: `secrets.token_bytes/token_hex/token_urlsafe` and `os.urandom` (so `uuid.uuid4` too) come from a second stream, `random.Random(seed + 1000003)`, one `getrandbits(8)` per byte. C#: `DetSecrets(new PyRandom(seed + 1000003))`.
- **SQLite `random()`** (`ORDER BY RANDOM()` in vibe.jokes) is overridden on the connection with a third stream, `random.Random(seed + 2000003).getrandbits(64)` as signed 64 bit. C#: `Memory(..., sqlRandom: new PyRandom(seed + 2000003).SqlRandom)`.
- **Time is virtual.** The clock state is one number, the monotonic value `m` (starts at `mono`, default 1000.0). `time.monotonic()` = `m`, `time.time()` = `start + (m - mono)` (start default 1767225600.0), computed exactly like that in both languages so the floats match bit for bit. A timer's deadline is `m + seconds` at the moment it is scheduled (asyncio: `loop.time() + delay`). `m` only moves when the event loop has nothing ready: the selector is asked to wait a positive timeout, a real 0.5 s poll of the sockets/self-pipe finds nothing, and then `m` jumps to exactly the earliest pending timer's deadline (not `m + timeout`, to avoid rounding). A zero timeout never moves the clock. So `asyncio.sleep(8)` costs no real time and timeouts never fire by accident. Python: the recorder patches `time.time` and `time.monotonic` BEFORE importing any Cinder module (defaults like `clock=time.monotonic` are captured at import) and runs a `SelectorEventLoop` with that selector (tests/parity/det.py). C#: `VirtualClock` + `VirtualLoop` (tests/Cinder.Fakes/Virtual.cs) must follow the same rule: keep `m`, deadline = `m + seconds`, firing sets `m = deadline`, `Time() = Start + (m - Mono)`. Timer ties: Python pops equal deadlines in heap order; avoid two timers with the same deadline in a scenario.
- **TZ=UTC**, `LANG=C.UTF-8`, `PYTHONHASHSEED=0` for both. parity.sh records every golden a second time with `PYTHONHASHSEED=1`; if the two Python runs differ, set iteration order leaked into the output and the scenario has to be fixed (or the recorder has to sort that spot), because C# can't reproduce Python hash order.
- **Each scenario runs in its own process** on both sides, so module globals (`web.board`, `progress.WOKE`, caches) start empty.
- **Env**: `MAINTENANCE_FILE` points at a path that never exists, `MEMORY_REFLECT=0`, nothing is read from cinder.env (the recorder never calls `config.load()` with the default path; the config comes from the scenario).

## Scenario format

One JSON object per line. `kind` says what it is. Lines run top to bottom; everything before the first `event` is setup.

```
{"kind":"meta","name":"plain_chat","seed":1,"start":1767225600.0,"mono":1000.0,"self_id":99,
 "persona":"You are Cinder.","config":{"allowed_guild_id":1,"owner_id":42,"context_messages":15,"cooldown_seconds":120.0,"max_rounds":6},
 "env":{"MEMORY_REFLECT":"0"}}
{"kind":"memory","call":"log_message","args":[10,8,"joe","pizza night was great"],"kwargs":{"message_id":40}}
{"kind":"surface","restricted":[12],"ranks":{"7":"crew"},"voice_channel":55}
{"kind":"llm","reply":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"reply_to","arguments":{"message_id":1,"text":"sup"}}}]}}
{"kind":"llm","error":"LLMError","message":"ollama unreachable: boom"}
{"kind":"deepseek","answer":"forty two"}
{"kind":"image","error":"ServiceError","message":"image 500: oom"}
{"kind":"event","type":"message","msg":{"id":1,"channel_id":10,"guild_id":1,"author_id":7,"author_name":"mia","text":"hey cinder","mentioned":true}}
{"kind":"event","type":"tick","seconds":60}
```

- `meta` (first line, exactly one): `config` keys are Python `Config` field names; anything missing takes the dataclass default. `self_id` is the bot's own user id.
- `memory`: a call on `Memory` by its Python name, positional `args`, keyword `kwargs` (C# maps `snake_case` to `PascalCase` method and `camelCase` parameter by reflection).
- `sql`: raw statement on the scenario DB.
- `surface`: how the fake Discord answers `restricted_channel`, `standing` and `voice_channel_of`.
- `llm`: appended to the ONE scripted LLM queue. The brain, the decider, rescue and reflection all share it in call order, like production shares one Ollama client. A `reply` is returned as is; an `error` line raises that error class with that message. An empty queue raises `LLMError("script ran out")`.
- `deepseek`: answers for `think_deeper`, in order (default `"forty two"`).
- `image`: results for `image.generate`, in order: `{"bytes_text":"png-bytes"}` (default) or an `error`. `progress()` always returns None.

### Events

| type | fields | Python call |
|---|---|---|
| `message` | `msg`: `Incoming` fields by Python name | `await core.on_message(Incoming(**msg))` |
| `steer` | `channel_id`, `hint` | `core.steer(channel_id, hint)` |
| `nudge` | `channel_id`, `hint` | `await core.nudge(channel_id, hint)` |
| `reaction` | `message_id`, `channel_id`, `user_id`, `emoji`, `added` | `feedback.react(memory, ..., owner_id=config.owner_id, self_id=self_id, author_id=self_id)`, what `bot.rated` does |
| `verify` | `user_id`, `name`, `bot`, `has_role`, `dm` (`"open"`, `"closed"`, `"error"`) | `await gate.verify(member)` with a fake member and guild (crew role exists) |
| `consent` | `user_id`, `yes` | `gate.choose(user_id, yes)` |
| `join` | same as verify | `await gate.on_join(member)` |
| `http` | `method`, `path`, `headers`, `json` | one request against `web.build_app(dash)` through aiohttp's TestClient |
| `tick` | `seconds` | `await asyncio.sleep(seconds)` inside the loop, so due timers fire in order and `m` ends at `m + seconds` |
| `voice_join` | `channel` | `await vm.join_vc(channel)` (voice scenarios only, see below) |
| `voice_leave` | `reason` (default `"asked"`) | `await vm.leave_vc(reason)` |
| `voice_speak` | `text`, `wait` | `vm.speak(text)` through `say` (errors logged as `speak_failed`); awaited when `wait`, else `ensure_future` |
| `voice_pcm` | `user_id`, `name`, `frames` (1), `every` (0.02), `level` (3000), `pattern` (`"square"` with `period` 48, else flat) | `vm.on_pcm(user_id, name, 1920 s16 samples)` per frame, `await asyncio.sleep(every)` between |
| `voice_state` | | `connected`, `talking`, `stubborn_now`, `seq`, `latest`, `latest_by`, `len(replies)`, `counts` |

Voice scenarios have a `"voice"` object in the meta line (`play_s` 0.737, `crowd` 3, `names` user id -> name, and any `VoiceManager` keyword like `stubborn` or `barge_ms`) and are recorded by `tests/parity/record_voice.py`. Setup lines `{"kind":"whisper","text":...}` queue transcripts (default `"hi cinder"`) and `{"kind":"reply","text":...}` queue what the listener speaks after the next heard utterance. Log entries: `{"link": "connect"|"play"|"stop"|"disconnect"}` (play has the wav blob, stop says if something was playing), `{"tts": "speak", "text"}` (returns `b"wav:" + text`), `{"whisper": "transcribe", "wav"}`, `{"record": kind, "text", "info"}` for `web.record_event`, `{"voice": "heard", "args": [...]}`. The C# runner keeps pending tasks across steps (`VirtualLoop.KeepPending`) like record.py's single coroutine does.

In `http` headers, the value `"$key"` is replaced by the dashboard key and `"$csrf"` by the last `csrf` value seen in a JSON response. Cookies from `Set-Cookie` are kept and sent back, like a browser.

## Transcript format (goldens)

Written with `json.dumps(x, sort_keys=True, ensure_ascii=False, indent=1)` and a trailing newline. C# writes the same bytes with `PyJson.Dumps(x, new JsonStyle(",", ": ", false, true, true, 1))`, so a golden can be compared with plain `cmp`.

```
{
 "scenario": "plain_chat",
 "schemas": {"<sha256 of canonical tool schema list>": [ ...full schemas... ]},
 "steps": [
  {
   "event": { ...the event line... },
   "result": "answered",
   "log": [
    {"llm": "chat", "messages": [...], "tools": ["reply_to", ...], "tools_sha": "ab12...", "think": null, "max_tokens": null, "temperature": null},
    {"tool": "reply_to", "args": {"message_id": 1, "text": "sup"}, "out": "replied with message 1001"},
    {"surface": "send", "args": [10, "sup", 1], "ret": 1001},
    {"deepseek": "ask", "question": "..."},
    {"image": "generate", "args": {"prompt": "...", "self_portrait": false, "tier": "sfw", "refs": null, "ref_scale": null}},
    {"voice": "join_vc", "args": [55]},
    {"dm": 7, "text": "...", "view": "ConsentView"}
   ],
   "stdout": ["msg from mia direct=True", "done sent=1 rounds=1 tools=1 failed=''"]
  }
 ],
 "db": {"messages": [[1, 1, 10, 7, "mia", "hey cinder", 1767225600.0, 0], ...], "facts": [...], ...}
}
```

- `log` is one ordered list for everything observable during that step. A `tool` entry is added when the dispatch starts (so the surface calls it makes come after it) and its `out` is filled in when it returns. A `tool` entry is only written for calls that go through `tools.dispatch`.
- `result`: what the handler returned (`"answered"`, `"quiet"`, `"skipped"`, ...), a JSON view of returned objects (`RunResult` as its dataclass fields), `null` for None. Exceptions become `{"raised": "ValueError('msg')"}` (Python repr).
- `http` results: `{"status": 200, "headers": {...}, "json": {...}}` or `"text"` for non JSON bodies and empty bodies (a `HEAD` answer has `Content-Type: application/json` but no body, so it's recorded as `"text": ""`). Headers kept: `Content-Type`, `Set-Cookie`, `Location`, `Allow`, `Cache-Control`, `Content-Security-Policy`, `X-Frame-Options`. CSP nonces and CSRF tokens are deterministic (seeded secrets), so they're compared as they are.
- bytes anywhere become `{"bytes": <len>, "sha256": "<hex>"}`. Pictures that went through an encoder (thumbnails, re-encoded favorites) become `{"image": "<format>", "w": W, "h": H}` instead, because SkiaSharp and Pillow never produce the same bytes.
- `db`: every table except `sqlite_%` and the FTS shadow tables (`*_fts`, `*_fts_data`, `*_fts_idx`, `*_fts_docsize`, `*_fts_config`, `*_fts_content`), rows as lists in column order, ordered by rowid. Floats keep Python's repr (`1767225600.0`, `1e+16`).
- `stdout`: every `print` line of that step, in order, as text. C# prints go through `Platform.Out`.

### Exact log entries (what record.py writes)

- surface, always all positional args with defaults filled in, `ret` is the return value (`null` for none):
  `send [channel, text, reply_to]`, `say [channel, text]`, `send_status [channel, text]` (ret = new id), `edit_status [channel, message_id, text]`,
  `send_image [channel, <bytes>, filename, replace]` (ret = `replace` if given, else a new id), `react [channel, message_id, emoji]`,
  `start_typing [channel]`, `stop_typing [channel]`, `set_avatar [<bytes>]`, and the queries
  `restricted_channel [channel]` (ret true for ids in `restricted`), `standing [user_id]` (ret `"crew"` unless `ranks` says otherwise), `voice_channel_of [user_id]` (ret `voice_channel`, default 55). Ids start at 1001 (counter 1000, pre-increment).
- `{"llm": "chat", ...}` is written before the reply is popped, so a call that raises still shows. `tools` is the list of function names, `tools_sha` the sha256 of `json.dumps(tools, sort_keys=True, ensure_ascii=False, separators=(",", ":"))`, and the full list goes once into `schemas[sha]`.
- `{"image": "generate", "args": {"prompt", "width", "height", "self_portrait", "refs", "ref_scale", "tier"}}` before the result is popped; a scripted `error` raises after logging. `{"image": "load"}` / `{"image": "unload"}`.
- `{"deepseek": "ask", "question": q}`, `{"voice": "join_vc", "args": [channel]}`, `{"voice": "leave_vc", "args": [reason]}`, `{"screen": "shot"}`, `{"screen": "clip", "args": [seconds]}`.
- gate: `{"dm": user_id, "text": text, "view": "ConsentView", "ok": true|false}` (written before a closed DM raises), `{"add_role": user_id, "role": "Cinder crew", "reason": "Cinder verify"}`.
- results: tuples become lists (`gate.verify` gives `[true, "check your DMs, ..."]`), dataclasses become dicts, sets become sorted lists.

### How record.py builds things

```
config  = config.Config(**meta["config"])            # db_path defaults to ":memory:" when missing
memory  = db.Memory(":memory:"); memory.db.create_function("random", 0, sql_random)
surface = det.Surface(log)                            # ranks dict, voice_channel 55
llm     = det.LLM(log)                                # one queue for everything
tools   = tools.Tools(surface, memory, image=det.Image, deepseek=det.DeepSeek, voice=det.Voice, self_id=meta.self_id, screen=det.Screen)
          # gpu None, no web/profile/desktop/shell extras, clock left at its default (time.time, virtual)
          # tools.dispatch is wrapped to write the {"tool": ...} entry
agent   = agent.Agent(llm, tools, meta.persona, max_rounds=config.max_rounds)   # gpu None, timeout default LLM_TIMEOUT
decider = decide.Decider(llm, cooldown=config.cooldown_seconds)
core    = core.Cinder(config, memory, agent, decider, surface)
gate    = gate.Gate(memory, config)
guild   = Guild(id=config.allowed_guild_id, roles=[Role(1, "@everyone"), Role(77, "Cinder crew")])
member  = Member(guild, id, display_name=name, name=name, bot, roles=[crew role] if has_role else [], dm)   # send(text, view=None), add_roles(role, reason=None)
          # dm "closed" raises discord.Forbidden(status 403), "error" raises discord.HTTPException(status 500)
dash    = web.Dash(client, config, config.web_key, config.base_path, smi=-> "RTX, 6000, 16000, 12\n", apps=-> "1234, /usr/bin/ollama, 5000\n",
                   live=det.Live(), root=<tmp with persona.md (persona + "\n"), appearance.md "gray hair\n", look.txt "1girl, cat ears\n">, data=<tmp>/data)
          # client = SimpleNamespace(memory, tools, core, gpu=None, voice=None, reflector=None, gate, surface, user.id=self_id,
          #                          latency=0.05, owner_cache=config.owner_id, is_ready=lambda: True); no get_guild/get_channel
          # target, clock, mono left at defaults (web.board, virtual time.time / time.monotonic)
http    = aiohttp TestClient(TestServer(web.build_app(dash), host="127.0.0.1")) with a resolver that never uses threads
```

det.Live answers: text_channels `[{"id":"10","name":"general","kind":"text"}]`, voice_channels `[{"id":"55","name":"hangout","kind":"voice","people":[]}]`, member_name None, everything else empty.

## C# runner

`cinder-parity run <scenario.jsonl> <out.json>` builds the C# objects the same way record.py builds the Python ones (same constructor arguments, same fakes from `tests/Cinder.Fakes`), runs the events on `VirtualLoop`, and writes the transcript. Events whose C# side isn't ported yet write `{"result": {"not_ported": "<what>"}}`, so the diff shows exactly where parity is still missing.

`cinder-parity diff <golden.json> <ours.json> [N=20]` walks both JSON trees and prints the first N differences as `path: python=... csharp=...`, with the step's event above each one.

`cinder-parity all <scenario dir> <golden dir> <out dir>` runs every scenario (each in its own process) and diffs.

## Adding a scenario

1. write `parity/scenarios/NN_what.jsonl`
2. `scripts/parity.sh record NN_what` writes `parity/goldens/NN_what.json` from Python (twice, with two hash seeds, and fails if they differ)
3. `scripts/parity.sh check NN_what` runs C# and diffs against it
4. commit the scenario and the golden together

Porters add scenarios for their own area (P6/P7 for the Discord and voice paths need fake guild/member objects in both fakes; extend the event table here when you add a new event type, and add the same event to `record.py` and the C# runner in the same commit).

## Known gaps

- FTS5 ranking: Python's sqlite is 3.46.1, the C# bundle is 3.53.3. bm25 hasn't changed between them, the schema test and the memory tests pass, but `ORDER BY rank` ties could in theory break differently. Any search scenario that diffs on order is a real finding.
- Astral letters and digits (math alphanumerics like `\U0001D41A`) count as `\w`/`\d` in `Py.Re` like in Python (P2 added the astral ranges from the 16.0 tables); `parity/vectors/p2.json` checks ~1000 adversarial strings against 89 patterns.
- `Py.Re` turns negated character classes and `.` into code point aware groups (a surrogate pair is one character, like in Python). Lone surrogates don't match a negated class.
- aiohttp vs Kestrel: Cinder.Web never lets ASP.NET write a body, cookie or error page itself. Bodies come from `Py.JsonDumps`, `Set-Cookie` is written as a raw header copied from the golden, 404/405 come from `Router` (`404: Not Found`, `405: Method Not Allowed`). Headers we don't compare (`Date`, `Server`, `Content-Length`) are free to differ.

## Avatar face layer (C# only, on purpose)

The avatar events differ from Python by design: `FaceDirector` (src/Cinder.Core/Avatar) reads every reply, spoken part and directed incoming message and sends extra `emotion`, `listening` and `emote` events, and `speak.emotion` comes from the classifier instead of only `[tag]`/mood. No golden changes: the parity recorders don't capture avatar events, the rig bus has no viewers, and the layer uses its own seeded rng (never `Rng.Global`) and prints nothing. Every scenario still matches. `Tools.CleanText` now strips inline face markers like `[smug]` (never in any scenario), so a scenario whose fake LLM writes one would differ in the sent text. One existing test changed: `AvatarTests.Core_thinks_before_the_llm` now allows `listening`/`emotion` before `thinking`.

## Voice turns and name use (C# only, on purpose)

Voice now differs from Python by design, and the goldens for 90-93 were recorded from C# (not Python) after the change:

- Whisper junk (empty, "you", "Thank you.", music/noise tags, bare fillers like "mm-hmm" or "oh. oh.") is dropped before it becomes a turn. Three junk lines in a row mark the speaker as background noise, so their mic no longer holds her replies or barges in.
- Directed-ness is decided once, in `VoiceManager.Directed`: she is named (vocative, see below), only one human is in the call, the same speaker named her in the last 8 s, or within 12 s after her line the person she answered (or anyone in a 2-person call, or a line about "you/she/her") talks. Everything else reaches the core as listen-only, so undirected chatter never runs the LLM (the voice decider is not called from live voice any more; she can still speak up on her own through the initiative path).
- Directed lines go through `VoiceQueue`: one brain turn at a time, lines from the same speaker merge, at most 2 waiting (oldest dropped), lines older than 25 s dropped, two people within 8 s get a brief answer each.
- A reply is only stale when the same speaker said something newer to her or it is older than 25 s (the "two other people talked" rule is gone), and a newer reply only replaces a waiting reply to the same speaker.
- Per-turn timing has queue and hold parts, and every drop logs `dropped: <reason>`.
- `Incoming.Called` (set only by `CinderClient.Heard`) turns on the voice answer rules in `CinderCore`: `CalledNote` instead of `VoiceNote`, one retry with a nudge on empty output, then a short line from `VoiceAcks`. Scenarios never set it, so 06, 33, 63 and 68 still match Python.
- Text: `NameUse.Read` (src/Cinder.Core/Brain/NameUse.cs, all word lists in one place) decides whether "cinder" in a message calls her or talks about her ("cinder is funny", "tell cinder", "cinder's voice"). Only a call, an @mention or a reply to her counts as direct; a third-person mention goes through the normal chime path. The owner gets the softer read on unclear lines. Every existing core scenario still matches.
- The packets line shows real DAVE state from Discord.Net (`dave v1 ready=True users=.. ok=.. plain=.. failed=..` or `dave off, plain audio`), and the dashboard `dave` object has `on`, `version`, `text` and the real counters.

## Screen share in the Activity (C# only, on purpose)

Python answered "share your screen" / "go live" with an 8 s clip and the line "Discord doesn't let bots go live". C# shows her desktop live in the Cinder Activity instead (`src/Cinder.Core/Tools/ScreenShare.cs`, seam `ScreenShare.Stage` set by `WebApp.StartWeb`):

- new tool `stage_screen` (`on`, default true; false hides) at the end of `Tools.Schemas()`, offered by its own `Tools.Extras` entry (`ScreenShare.Offer`), allowed in voice. Also added to `leadToolNames` and `ToolTalk`. `Activity.Handlers()` is gone, the handler lives in `Tools`.
- `CinderCore.VoiceRequest` checks `ScreenShare.Ask` before `ClipAsk`/`ShotAsk`. With a stage wired it decides (activity off / the owner's switch off / nobody in voice / live), turns her switch on only when someone can watch, and adds a note that points to the activity button, Screen tab. With no stage (the parity runner) it falls through to the old clip, minus the "can't go live" line.
- her switch hides itself after 5 min with nobody watching (no frame requests and no open activity view) or 30 min with no window change (`Stage.AloneOff`/`IdleOff`, `Activity.Sweeper` every 30 s). The owner switch is never touched.
- new slash subcommand `/cinder activity on|off|screen on|off|status` (owner only).

Tests that compare with Python leave the additions out on purpose: `Tool_schemas_match_python_bytes` hashes the schemas without `stage_screen`, `Slash_tree_matches_python` drops `activity`, the `TOOL_TALK`, `LEAD_TOOL` and `EXTRAS` vectors skip it, `AgentTests.System_prompt` counts `stage_screen` in its tool total. Goldens re-recorded from C# for this (only the tool lists changed): `61_nudge` (full schema list) and `81_web_controls` (`/api/tools`); both now carry `stage_screen` and master's `set_background`. No scenario asks for a screen share, so no other golden moved for this. Still differing after the merge and not from this change: `06_join_vc`/`33_voice_wish_typo` (only the owner can make her leave), `80`/`83`/`84` (newer Python ui pages), `85`/`86` (watch `open`/`block` fields).

## Outfits (C# only)

28 names now (6 recolors and 21 new garments, art in /srv/cinder/avatar/base-<name>.png, registered in atlas.json `outfits`). Python never had set_outfit, so there is nothing to match. Auto picks look at mood, hour and the room (Outfits.Auto), Resolve prefers the new garment names over colour words ("black turtleneck" is turtleneck). Names are 3 to 16 lowercase letters because the thumbnail route and Resolve strip everything else.

## Steam, Roblox and Minecraft (C# only)

Tools steam_status, steam_search, steam_install, steam_launch, steam_stop, steam_uninstall, game_session, launcher_status, launcher_install, launcher_launch, launcher_stop and the slash commands steam and game have no Python equivalent. The pinned vector tests filter them out like set_outfit and stage_screen. Docs: docs/steam.md, docs/launchers.md.
