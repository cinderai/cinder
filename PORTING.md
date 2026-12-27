# Porting Cinder to C#

How the C# bot lines up with the Python one, and what to do when you port more of it. The Python bot lives in `../cinder-ui` and it's the spec for anything that came from there: if this file and the Python code disagree, the Python code wins and this file needs a fix.

C# has grown a lot that Python never had (games, the Activity, the public site, her face, outfits). None of that has to match anything. The rules below are for ported code.

## It has to match exactly

Ported code has to behave **exactly** like the Python it came from. Same replies to the same inputs, same DB rows, same JSON from the dashboard, same lines on stdout. Two things check it: the pytest suite rewritten in xUnit, and `scripts/parity.sh`, which replays scripted scenarios through both bots (PARITY.md, including what differs right now).

- Copy every string literal, prompt, regex, error message, log line, JSON key and SQL statement **byte for byte**. That includes typos and odd punctuation. If Python says `"done sent=%d rounds=%d tools=%d failed=%r"`, C# says `Py.F("done sent=%d rounds=%d tools=%d failed=%r", ...)`.
- Write invisible and lookalike characters (zero width spaces, Cyrillic letters, emoji) as `\uXXXX` / `\UXXXXXXXX` escapes, never pasted. `python -c "print(ascii(x))"` dumps them. Add them to `Constants_survive_retyping` (tests/Cinder.Tests/PyTests.cs) with a value from `parity/gen/gen_vectors.py`.
- Bugs and odd behaviour get ported too. If you find one, port it as it is and open an issue. Fixing it is a separate change.
- No comments or docstrings in C# code, not even "why" lines. Short human names, short plain commit subjects.

## Layout

```
Cinder.sln
Directory.Build.props        net10.0, nullable, implicit usings
Directory.Packages.props     central package versions
libs/                        Discord.Net 3.20.1 with the DAVE fix (libs/PATCHES.md), referenced by HintPath
src/Cinder.Core/             everything that isn't Discord or HTTP
  Py/                        Py helpers: random, regex, json, formatting, difflib, html
  Contracts/                 interfaces, models, Platform, loop, real implementations of the platform interfaces
  Data/                      config.py (Config, Settings, cinder.toml), db.py (SqlDb, Memory + Db)
  Memory/                    memory.py, feedback.py, vibe.py, refs.py, mentions.py, life.py
  Safety/                    safety_terms.py, plus the C# output filter
  Clients/                   llm.py, services.py, gpu.py, plus the hosted API clients
  Brain/                     agent.py, decide.py, core.py, progress.py, convo.py, initiative.py
  Tools/                     tools.py, shell.py, desktop.py, profiles.py, webtools.py, screen.py, messaging.py
  Voice/                     voice.py (everything that isn't Discord.Net)
  Train/                     train_export.py, train_gate.py, train_clean.py, plus the schedule and checks around them
  Watch/                     watch.py, plus her own eyes
  Avatar/                    avatar.py, plus the face layer, outfits and scenes
  Web/                       web.py's Board, watch, record_event and Redactor (Core needs them, so they live here)
  Bridge/ Fast/ Rpc/ Steam/  C# only: game bridge, fast game loop, Discord rich presence, games and launchers
src/Cinder.Discord/          bot.py, gate.py, web_live.py, profiles.Account, initiative.Drive, voice.py's Discord.Net part
src/Cinder.Web/              web.py's server half, web_api.py (Dash, partial over several files), the other web_*.py files, Activity, public site
src/Cinder.Host/             main.py (assembly name `cinder`) and the subcommands
tests/Cinder.Fakes/          conftest.py fakes + VirtualClock/VirtualLoop, shared by tests and parity
tests/Cinder.Tests/          xUnit, one class per ported pytest file plus the C# only ones
tools/Cinder.Parity/         replay runner + diff (PARITY.md)
tools/Cinder.Probe/          live voice probe
tools/Cinder.FastBench/      benchmark for the fast game loop
tools/filter-eval/           output filter evaluation
parity/                      scenarios, goldens, vectors, generators
ui/site/                     public site pages
scripts/                     build.sh, run-tests.sh, parity.sh, desktop and GPU setup
```

The dashboard's UI files aren't in this repo. Cinder.Web serves `<Config.Root>/ui` (or `CINDER_UI`) straight from cinder-ui, with the same URL paths and JSON shapes. `Config.Root` is `$CINDER_ROOT` or the folder of the executable. `scripts/build.sh` copies `ui/`, `persona.md`, `appearance.md`, `look.txt` and `desktop_apps.json` from `../cinder-ui` into `publish/`, and `ui/site` from here.

`services/` (whisper_server, image_server, tts_server, lazy_model, lora) stays Python. Those are separate processes on the GPU box. `train_lora.py` stays too because it needs torch, and `TrainGate` runs it as a subprocess with `TRAIN_PYTHON`.

## Interfaces (src/Cinder.Core/Contracts)

Code against these and not against each other's classes, so tests and parity can swap in fakes.

| interface | Python thing it stands for |
|---|---|
| `IClock` | `time.time`, `time.monotonic`, `asyncio.sleep`, `asyncio.wait_for`, `asyncio.wait({t}, timeout)` |
| `IRandom` (`PyRandom`) | the global `random` module (one shared instance, `Platform.Random`) |
| `ISecrets` | `secrets.*`, `os.urandom`, `uuid.uuid4` |
| `IFileSystem` | `Path.read_text/write_bytes/exists/unlink/iterdir/stat/mkdir/rename` |
| `IProcessRunner`, `IProcessHandle` | `asyncio.create_subprocess_exec`, `subprocess.run`, process groups, signals |
| `IOutput` | `print(..., flush=True)` |
| `Env` | `os.environ` |
| `Platform` | the bundle of the above, passed to every constructor that needs one of them |
| `ISurface` | `DiscordSurface` / conftest `FakeSurface` |
| `ILlmClient`, `IOllama`, `IDeepSeek` | `OllamaClient`, `DeepSeekClient` |
| `IModelService`, `IImageClient`, `IWhisperClient`, `ITtsClient` | `services.py` clients (`/health`, `/load`, `/unload`, ...) |
| `IGpu` | `GpuManager` |
| `IHeld` | the training hold. `web_train.block_gpu` replaces `gpu.ensure` and `llm.chat` with "busy" functions; C# sets `Held = "the gpu is busy with training, she's offline until it ends"` and `Ensure`/`Chat` throw `RuntimeError(Held)`. `Reflector.busy` checks `gpu.Held != null` where Python checks `"ensure" in vars(gpu)` |
| `IVoiceControl`, `IVoice` | `VoiceManager` as seen by tools / by bot and dashboard |
| `IVoiceLink`, `VoiceConnector`, `PcmSink`, `VoiceListener` | `DiscordLink`, `discord_connector`, `on_pcm`, `set_listener` callback |
| `IScreen` | `X11Grabber` |
| `IFetcher`, `ISearch` | `webtools.Fetcher`, `DdgsSearch` |
| `IAccount` | `profiles.Account` (implemented in Cinder.Discord as `DiscordAccount`) |
| `IToolbox`, `IToolGroup`, `ToolSpec`, `ToolArgs`, `ToolRun`, `ToolAround` | `Tools`, the `web/profile/desktop/shell` extras with `handlers()` and the `extra.tools = self` back reference, `web.watch_tools` wrapping `dispatch` |
| `IAgent`, `IDecider`, `IMessageHandler`, `IReflector` | `Agent`, `Decider`, `core.Cinder`, `memory.Reflector` |
| `ILive` | `web_live.DiscordLive` |
| `IBot` | the `client` object the dashboard and reflector read (`memory`, `tools`, `voice`, `core`, `gpu`, `reflector`, `is_ready`, ...) |
| `Incoming`, `RunContext`, `RunResult` | the dataclasses, same fields and defaults, plus C#-only ones with defaults |

Python patches objects at runtime in a few places. These are the C# hooks for it:

| Python | C# |
|---|---|
| `web.watch_tools(tools)` wraps `tools.dispatch` | `IToolbox.Around` |
| `tools.on_image = dash.keep_image` | `IToolbox.OnImage` (`data, prompt, mine`) |
| `tts.tuning = dash.tune` | `ITtsClient.Tuning` |
| `tools.surface = surface` in `make_core` | `IToolbox.Surface` setter |
| `extra.tools = self` | `IToolGroup.Tools` |
| `profiles.add_pronouns` replaces `agent.system_prompt` | `IAgent.PromptHook` (`notes => prompt`) |
| `gpu.ensure = busy`, `llm.chat = busy` | `IHeld.Held` |
| `client.reflector = Reflector(...)`, `voice.connector/namer/crowd = ...`, `tools.profile.account = Account(...)`, `tools.self_id = user.id` | plain settable properties |
| `decider.gpu = agent.gpu` when it was None | `IDecider.Gpu` setter |

`IBot.Gate` is an `IGateView`, which is all the dashboard gets to see of the gate.

## Naming

- Module level functions and constants become **static members of the module's home class** (symbol map at the bottom: `db.py` -> `Db`, `memory.py` -> `Mind`, `tools.py` -> `Tools`, `core.py` -> `CinderCore`, `web.py` -> `WebMod`, ...). Classes keep their Python name except for a few: `core.Cinder` -> `CinderCore` because `Cinder` is our root namespace, both `Runner`s -> `ShellRunner`/`DesktopRunner`, `train_gate.State` -> `TrainState`, `web_train.Job` -> `TrainJob`, `TTSClient` -> `TtsClient`, `LLMError` -> `LlmError`.
- `snake_case` -> `PascalCase` for methods, properties and constants: `fts_query` -> `FtsQuery`, `LAG_LINE` -> `LagLine`, `SUMMARY_MAX` -> `SummaryMax`. Parameters `snake_case` -> `camelCase`: `channel_id` -> `channelId`.
- When a constant and a function would get the same name, the constant gets `Re` (compiled regex) or `Set` (anything else): `safety_terms.MINOR` -> `SafetyTerms.MinorRe`, `safety_terms.minor()` -> `SafetyTerms.Minor()`.
- Keep Python's parameter order and defaults. `None` defaults become nullable parameters. Python callables passed as clocks (`clock=time.monotonic`) become `Func<double>`; the default is `platform.Clock.Monotonic` (or `.Time` for `time.time`).
- One home class can be split over files with `partial`. `Tools` is mostly `Tools/ToolsText.cs` (filters and regexes) and `Tools/Tools.cs` (dispatch and handlers), and `Dash` is spread over `Cinder.Web/Dash*.cs`.
- Python exception classes become `PyError` subclasses whose `PyName` is the Python class name, because `%r` of an exception gets printed and logged (`Refused('slur')`, `LLMError('ollama unreachable: ...')`). Subclass the right base (`Refused : ValueError`, `JsonDecodeError : ValueError`) so `catch (ValueError)` catches what `except ValueError` catches. Builtins: `ValueError`, `TypeError`, `KeyError`, `RuntimeError`, `OverflowError`, `PyTimeoutError` (`TimeoutError()`, what `asyncio.wait_for` raises), `PyCancelled`. `str(err)` is `e.PyStr`, `repr(err)` is `e.PyRepr`, `str(err) or type(err).__name__` is `e.PyStr.Length > 0 ? e.PyStr : e.PyName`.
- Non Python exceptions (HttpRequestException, IOException, SqliteException, Discord.Net's) never leak into strings that Python would have built from its own exception. Map them at the boundary to the PyError Python would have raised there (`aiohttp.ClientError` -> `LlmError("ollama unreachable: %s")` etc.) and keep the text.

## Python vs .NET: the traps, and the `Py` helper for each

`Py` (src/Cinder.Core/Py) is tested against vectors dumped from Python 3.14 (`parity/vectors/py.json`) and against every regex call the pytest suite made when they were harvested (`parity/vectors/re.json`, about 6900 calls). Use it instead of the .NET equivalent **everywhere** Python semantics matter, which in ported code is nearly everywhere.

| Python | trap in .NET | use |
|---|---|---|
| `re.compile(p, flags)` | `\w`, `\b`, `\s`, `\d` mean different things in .NET (.NET `\w` includes combining marks, Python's includes `No`/`Nl` numbers; Python `\s` includes `\x1c-\x1f`); `re.I` matches `ſ`/`İ`/`ı` like `s`/`i`, .NET doesn't; `(?P<n>)`, `(?P=n)`, `{,n}`, `\Z` don't exist or mean other things; .NET numbers named groups after unnamed ones; `.` and `[^...]` in .NET match half a surrogate pair; `re.X` whitespace rules differ | `Py.Re(pattern, PyReFlags.I \| PyReFlags.X)` -> `PyRegex` with `Search`, `Match` (anchored at pos like `re.match`), `FullMatch`, `FindAll` (Python's 0/1/n group shapes), `FindIter`, `Sub` (Python template `\1`, `\g<name>`, or a `Func<PyMatch,string>`), `Subn`, `Split` (groups included, `null` for unmatched). Always pass the Python pattern string unchanged (copy the raw string into a C# verbatim `@"..."` string, double any `"`). Never use `new Regex` directly. `re.escape` is `Py.ReEscape` |
| `str.lower()` / `upper()` | ToLowerInvariant has no `İ` -> `i̇`, no final sigma, no `ß` -> `SS` | `Py.Lower`, `Py.Upper`, `Py.Capitalize` |
| `len(s)`, `s[a:b]`, `s.find`, `s[:200]` | .NET counts UTF-16 units, an emoji is 2, slicing can split it | `Py.Len`, `Py.Slice(s, a, b)` (negative indexes work), `Py.Head(s, n)`, `Py.Find`, `Py.RFind`. Use them for every length limit and cut |
| `s.strip()`, `s.split()`, `s.splitlines()`, `isspace()` | .NET `Trim()`/`Split()` whitespace sets differ (`\x1c-\x1f`, `\x85`); `splitlines` breaks on `\v \f \x1c \x1d \x1e \x85    ` | `Py.Strip/LStrip/RStrip(s, chars?)`, `Py.Split(s)`, `Py.Split(s, sep, max)`, `Py.RSplit`, `Py.SplitLines`, `Py.Partition`, `Py.IsSpaceStr`, `Py.IsDigitStr`, `Py.IsAlnumStr` |
| `str.translate`, `str.maketrans` | | `Py.Translate`, `Py.MakeTrans` |
| `unicodedata.normalize`, `combining` | `combining` isn't a .NET category check | `Py.Nfkc/Nfkd/Nfc/Nfd`, `Py.DropCombining`, `Py.IsCombining` (needs ICU: never turn on InvariantGlobalization) |
| `"%s %d %r %.1f" % (...)` | `string.Format` and interpolation format differently (`True`, `None`, `1.0`, `repr` quotes) | `Py.F(fmt, args...)` |
| `str(x)`, `repr(x)` | `ToString()` gives `True`/`False`, `1E+16`, no quotes | `Py.Str`, `Py.Repr`, `Py.FloatRepr` |
| `int(x)`, `float(x)` | parse rules and error texts | `Py.Int`, `Py.Float`, `Py.ParseInt`, `Py.ParseFloat` (whitespace, `_`, `+`, `inf`, `nan`, Unicode digits, Python's exact error messages) |
| `round(x)`, `round(x, n)` | `Math.Round` defaults differ and isn't exact for `n > 0` | `Py.Round(x)` (banker's, returns long), `Py.Round(x, n)` (correctly rounded like CPython) |
| `json.dumps` | System.Text.Json uses `,`/`:` separators, escapes differently, writes `1E+16`, sorts nothing, throws on NaN | `Py.JsonDumps(obj)` = Python defaults (`", "`, `": "`, `ensure_ascii`). `JsonStyle.Utf8` = `ensure_ascii=False`, `JsonStyle.Compact` = `separators=(",", ":")`, `with { SortKeys = true }`, `with { AllowNan = false }`, `with { Indent = 1 }` |
| `json.loads`, `JSONDecoder().raw_decode` | System.Text.Json rejects `NaN`, duplicate keys, lone surrogates, has other error texts | `Py.JsonLoads`, `PyJson.RawDecode(text, idx)` (code point indexes, no whitespace skipping at idx, Python's exact error messages incl. `line X column Y (char Z)`) |
| dicts | `Dictionary` order breaks after `Remove`; `dict(row)` | `Row` (OrderedDictionary) for DB rows and dict-like data, `JsonObject` for JSON data (insertion ordered, duplicate keys keep their first position like Python) |
| `sorted(...)`, `.sort(key=...)` | `OrderBy` on strings is culture sensitive; `List.Sort` isn't stable; `False < True` | `Py.Sorted(items, key, reverse)` (stable, code point ordinal for strings, bools sort False first). Ordinal everywhere: `Py.Ordinal`. `sorted(set, key=len)` in Python breaks ties by hash order; if that reaches output, the scenario or the recorder has to change (PARITY.md) |
| `random.*` | `System.Random` is a different generator | `platform.Random` (`PyRandom`): `Random()`, `Choice`, `Shuffle`, `Sample`, `RandInt`, `RandRange`, `Uniform`, `GetRandBits`. Same call order as Python, same instance for every module |
| `time.time()`, `time.monotonic()` | | `platform.Clock.Time()`, `.Monotonic()`. Never `DateTime.Now` |
| `time.strftime(fmt, time.localtime(t))` | | `PyTime.Strftime` in `Cinder.Web/Dash.cs` (`%Y %m %d %H %M %S` only are used); parity runs with `TZ=UTC` |
| `hashlib.sha256(...).hexdigest()`, `hmac.compare_digest` | | `Py.Sha256Hex`, `CryptographicOperations.FixedTimeEquals` |
| `base64`, `secrets.token_urlsafe` | | `Py.UrlSafeB64`, `platform.Secrets.TokenUrlSafe` |
| `bytes.decode("utf-8", "replace")` | | `Py.DecodeUtf8Replace` |
| truthiness `if x:` | | `Py.Truthy(x)` when the type is dynamic; plain C# checks when it's not |
| `difflib`, CPython's "Did you mean" in TypeErrors | | `Difflib` (`Py/PyDifflib.cs`), ported from CPython's code, with vectors. "Did you mean" is `Suggest` in `Tools/Tools.cs` |

Also: `Tools.CleanText` throws without an rng, so pass `platform.Random.Random`. `Desktop.CheckCombo` throws `ValueError`. `Desktop.Nearest` returns `(Text, Spot(X, Y))` and `WebTools.HtmlText` returns `(Title, Body)`.

## Async, threading, time

- Python runs everything on one asyncio loop thread, and C# does the same: production runs on `EventLoop` (a single threaded `SynchronizationContext`, `src/Cinder.Core/Contracts/Loop.cs`), tests and parity on `VirtualLoop`. Discord.Net events and Kestrel requests arrive on other threads and hop onto the loop with `loop.Invoke(...)`. Don't touch the core objects from another thread.
- In code that runs on the loop, **never** use `Task.Run`, `ConfigureAwait(false)`, `Task.Delay`, `Thread.Sleep`, `.Wait()`, `.Result`, timed `CancellationTokenSource` or `WaitAsync(TimeSpan)`. Use `platform.Clock.Sleep`, `platform.Clock.WaitFor(ct => work(ct), seconds)` (throws `PyTimeoutError` and cancels the work, like `asyncio.wait_for`) and `platform.Clock.WaitDone(task, seconds)` (`asyncio.wait({task}, timeout)`). Some C#-only parts (video stream, rich presence server, the status and profile picture timers) do use real tasks and delays, so don't copy them into ported code.
- `asyncio.ensure_future(coro)` / `create_task` starts on the NEXT loop turn: use `Aio.Spawn(() => work())`. A direct call runs synchronously up to the first await and reorders observable calls.
- `asyncio.Lock` is `AsyncLock`: `Locked` is `lock.locked()`, `async with lock:` is `using (await lock.Hold()) { ... }`.
- `async def` -> `async Task<T>`. Pass a `CancellationToken` where Python code gets cancelled (`task.cancel()`), default otherwise.
- Blocking work Python does inline (sqlite, file reads) stays inline and synchronous in C#.

## Dependency injection

Plain constructors, same argument order as Python, plus a `Platform platform` argument where the class needs the clock, randomness, files, processes, secrets, env or stdout. There's no DI container. `Cinder.Host/Program.cs` wires everything by hand. No static mutable state except where Python has module globals (`web.board`, `progress.WOKE`, `Db.PerAbout`, ...), and those are public static properties so tests can reset them like pytest's monkeypatch.

## Logging and stdout

Every `print(...)` in Python becomes `platform.Out.Print(Py.F(...))` with the same text. People read stdout and so does the parity diff. No `ILogger`, and no Console.WriteLine in ported library code (the subcommands and startup errors do write to the console). Discord.Net only logs critical errors unless `VOICE_DEBUG=1`, and lines holding `secret_key` or `token` are left out, like `voice.debug_logging` does. Its debug lines aren't discord.py's, that part can't match.

## Config and env

`Config` has the same setting names and defaults as `config.py`. At startup `Settings.Boot` puts the process environment on top of `cinder.env`, fills in whatever is still missing from `cinder.toml`, and writes everything that isn't a secret back into the process environment.

That last step is for the module level env reads (`LLM_TIMEOUT`, `DECIDE_TIMEOUT`, `MEMORY_REFLECT*`, `MEMORY_PER_PERSON`, `MEMORY_NOTES_CHARS`, `VOICE_SILENCE_MS`, `VOICE_DEBUG`, `TTS_*`, `TRAIN_*`, `WEB_OWNER_USER`, ...). Where Python reads one into a module constant, C# reads it once into a settable static so tests can change it. `Db.PerAbout` is the example to copy.

Three variables are about where files are: `CINDER_ROOT` (persona.md, ui/, data/; defaults to the executable's folder), `CINDER_UI` (the dashboard's ui folder, defaults to `ui` under the root) and `CINDER_CONFIG` (path to the toml).

## Database

- Same files, same SQL. `Memory` opens `data/cinder.db` like `db.Memory`, creates and migrates the schema step by step (SchemaTests compares it with Python's `sqlite_master`), and keeps FTS5 in sync with the same triggers. C#-only features add tables and `gate_state` keys on top. It uses Microsoft.Data.Sqlite with the bundled e_sqlite3 (3.53.3, FTS5 built in).
- Use `memory.Sql.Rows/Row/Scalar/Exec/Script` with `?` placeholders exactly like `memory.db.execute`. `Rows` gives `List<Row>` (`dict(r)`), `Exec` gives `RowCount` and `LastRowId` (`cur.rowcount`, `cur.lastrowid`). Bind `long`, `double`, `string`, `byte[]`, `bool` (as 0/1) and `null`. Python writes floats for `time.time()` and ints for ids: keep the same .NET types, or REAL/INTEGER storage differs.
- Tables that belong to other modules (`feedback`, `profile_log`, `desktop_log`, `shell_log`) are created lazily by their module, with the exact `CREATE` text from Python.
- The connection is autocommit; Python commits after every write anyway.

## Tests

- One xUnit class per pytest file: `tests/test_<x>.py` -> class `<X>Tests` (PascalCase of `<x>`: `test_dash_tabs.py` -> `DashTabsTests`, `test_memory_gpu.py` -> `MemoryGpuTests`). Big ones are `partial` over a few files, like `MemoryTests.cs` and `MemoryReflectTests.cs`.
- Test method name: drop `test_`, uppercase the first letter, keep the rest: `test_old_facts_table_migrates_in_place` -> `Old_facts_table_migrates_in_place`, so `grep` finds both. Parametrized tests become `[Theory]` with the same cases, one `InlineData`/`MemberData` row per pytest param.
- Fixtures: `memory` -> `new Memory(":memory:", clock, random)`, `surface` -> `FakeSurface`, `ctx` -> `new RunContext { ChannelId = 10, GuildId = 1, TriggerMessageId = 500, AuthorId = 7, AuthorName = "mia" }`, `tools` -> the `Tools` with the same fakes. `call()`/`say()` are `Llm.Call`/`Llm.Say`. `Clock` is `ManualClock` (`Now = 1000.0`). `tmp_path` is a temp dir you delete in `Dispose`. `monkeypatch` on module constants is setting the static and restoring it in `finally`.
- Async tests run on `VirtualLoop` when they touch sleeps or timeouts (`new VirtualLoop(new VirtualClock()).Run(async () => ...)`), plain `async Task` otherwise.
- Same assertions, same inputs, same order. Don't drop an assert because it's awkward in C#.
- Anything that builds the web app or touches the shared `Avatar.Bus` or `WebMod.Board` goes in the `core` collection (`[Collection("core")]`). App shutdown closes that bus, and parallel tests get flaky without it.

| pytest file | xUnit class |
|---|---|
| test_agent.py | AgentTests |
| test_avatar.py | AvatarTests, AvatarHttpTests, AvatarVoiceTests |
| test_core.py | CoreTests |
| test_dash.py | DashTests |
| test_dash_tabs.py | DashTabsTests |
| test_decide.py | DecideTests |
| test_desktop.py | DesktopTests |
| test_dm.py | DmTests |
| test_export.py | ExportTests |
| test_favs_dash.py | FavsDashTests |
| test_feedback.py | FeedbackTests |
| test_gate.py | GateTests |
| test_initiative.py | InitiativeTests |
| test_life.py | LifeTests |
| test_memory.py | MemoryTests |
| test_memory_gpu.py | MemoryGpuTests |
| test_mentions.py | MentionsTests |
| test_messaging.py | MessagingTests |
| test_profiles.py | ProfilesTests |
| test_progress.py | ProgressTests |
| test_qa.py | QaTests, QaCoreTests, QaToolsTests |
| test_refs.py | RefsTests |
| test_refs_dash.py | RefsDashTests |
| test_retrain.py | RetrainTests |
| test_safety_terms.py | SafetyTermsTests |
| test_screen.py | ScreenTests |
| test_shell.py | ShellTests |
| test_tools.py | ToolsTests |
| test_train.py | TrainTests |
| test_vibe.py | VibeTests |
| test_voice.py | VoiceTests |
| test_voice_wiring.py | VoiceWiringTests |
| test_watch.py | WatchTests |
| test_web.py | WebTests |
| test_config.py | own tests on the C# side, ConfigCheckTests and ConfigFileTests |
| test_services.py | stays pytest, only the image client test is in ServicesTests |
| test_lora.py, test_train_*.py | stays pytest |

C# only tests go in their own classes (`PyTests`, `PyReTests`, `SchemaTests`, `ExtraTests`, `FaceTests`, ...), and don't name a new one after a pytest file. If you add a Py helper, add Python vectors for it to `parity/gen/gen_vectors.py` and regenerate with `scripts/run-tests.sh vectors`.

The other vectors have their own generator each, and most have a test that loads them by file name:

| vectors | generator | what's in it |
|---|---|---|
| `parity/vectors/p1.json` | `parity/gen/gen_p1.py` | memory guards and parsing, summaries, feedback and mood constants |
| `parity/vectors/p2.json` | `parity/gen/gen_p2.py` | text filters and regexes on made-up messages, difflib, `check_send` |
| `parity/vectors/p3.json` | `parity/gen/gen_p3.py` | Ollama, DeepSeek and service client replies, text tool calls, url and ip checks |
| `parity/vectors/p6.json` | `parity/gen/gen_p6.py` | slash command tree, intents, message chunks |
| `parity/vectors/p7.json` | `parity/gen/gen_p7.py` | initiative and convo regexes and helpers, `avatar.resolve`. No C# test reads this one yet |
| `parity/vectors/audio.json` | `parity/gen/gen_audio.py` | audioop results and wav files |
| `parity/vectors/html.json` | `parity/gen/gen_html.py` | `html_text` and `html.unescape`, it writes `Py/PyHtmlEntities.g.cs` too |

`parity/gen/gen_unicode.py` writes `Py/PyUnicodeData.g.cs`.

## Discord.Net

`libs/` holds Discord.Net 3.20.1 built from source with the DAVE fix from discord-net/Discord.Net#3288, referenced by HintPath in Cinder.Discord.csproj. `libs/PATCHES.md` says how to build it again. Newtonsoft.Json and libsodium come from NuGet because HintPath references don't pull dependencies. On the machine she runs on you also need `libdave.so` 1.2.1, `libopus` (apt libopus0 + a `libopus.so` symlink) and `ffmpeg` on PATH. `CinderClient.DaveAvailable()` checks for DAVE through `Discord.LibDave.Dave.CheckAvailability()`.

Voice comes in through `StreamCreated` and `GetStreams()` as decoded 48 kHz stereo s16 PCM per person, already decrypted by the patched DLLs. Playback is `CreatePCMStream(AudioApplication.Music, 128000, 200, 15)`, which are discord.py's encoder settings.

Inside `namespace Cinder.Discord`, never write `Discord.X`, it resolves to `Cinder.Discord.X`. The project has global usings for `Discord`, `Discord.WebSocket`, `Discord.Interactions` and `Discord.Audio`; use `global::Discord` if you must qualify. Snowflakes are `ulong` in Discord.Net and `long` in Cinder (all real ids fit), so convert at the Discord boundary only.

## Packages

| package | why |
|---|---|
| Microsoft.Data.Sqlite 10.0.15 | same `cinder.db` files, bundled e_sqlite3 has FTS5, lets us override `random()` for parity |
| SkiaSharp 4.159 + NativeAssets.Linux.NoDependencies | Pillow's jobs (open png/jpeg/webp/gif, thumbnails, blur, re-encode without metadata). MIT; ImageSharp 3.1 has open CVEs and 4.x needs a license key for Release builds |
| Newtonsoft.Json 13.0.4 | dependency of the patched Discord.Net DLLs |
| libsodium 1.0.22 | native library for Discord.Net's voice encryption |
| Tomlyn 2.11.6 | reads `cinder.toml` |
| xunit 2.9.3, xunit.runner.visualstudio 3.1.5, Microsoft.NET.Test.Sdk 18.12 | tests |
| Microsoft.AspNetCore.App (framework) | Kestrel for the dashboard; no MVC, no minimal API handlers, `Router` does routing so aiohttp's 404/405 texts stay |

Only add a package if Python uses a library for the same job and there's no sane BCL way. The version goes in Directory.Packages.props and the reason in this table.

## Where the newer Python modules went

`gen_map.py` doesn't know these modules, so they aren't in the symbol map.

| Python | C# |
|---|---|
| convo.py | `Brain/Convo.cs` (module functions are statics: `Convo.Hush/Chime/Sent/Extras/WantsQuiet`) |
| initiative.py `Initiative`, `talk_command`, `fine_name`, `first_line` | `Brain/Initiative.cs` (`marks` is `Marks`, `frozen` is `Frozen`, `mood_x()` is `MoodX()`) |
| initiative.py `Drive` | `Cinder.Discord/Drive.cs`, host is `IDriveSide` |
| life.py | `Memory/Life.cs` (`desktop_activity()` is `DesktopActivity`, the dict is `DesktopActivitySet`) |
| messaging.py `Messaging`, commands, `recent_messages`, `parse_request` | `Tools/Messaging.cs` (directory is `IDirectory`, rows are `Person`/`Place`/`ChatLine`, `REQUEST` is `RequestRe`) |
| messaging.py `DiscordDirectory` | `Cinder.Discord/DiscordDirectory.cs` |
| avatar.py | `Avatar/Avatar.cs` (`Avatar.Resolve/Express/Aliases`, `AvatarBus.Pin/Pinned()`), atlas checks in `Avatar/AvatarAtlas.cs` |
| web_avatar.py | `Cinder.Web/WebAvatar.cs` |
| web_talk.py | `Cinder.Web/DashTalk.cs`, `AddTalkRoutes(gets, posts)` for the route table |
| watch.py module (`VISION_MB`, limits, regexes, `SPEC`, `TRIGGER`, `scrub`, `read_vision`, `judge`, `fingerprint`, `difference`, `digest`, `watch_command`, `note()`, `boost()`, the global `live`) | `Watch/Watch.cs` `Sharing` (`Sharing.Live` is the global, settable) |
| watch.py `Watch`, `Session`, `Vision`, `WatchError` | `Watch`, `WatchSession`, `Vision` (wraps `OllamaClient`, `IModelService` named `vision`), `WatchError` (`Status`, `Text`); the vision side is `IVision.Look` |
| web_watch.py `Public`, `Admin`, `mount`, `user_of`, `read_capped` | `Cinder.Web/WebWatch.cs` `WatchPublic` (`IOpenUsers`), `WatchAdmin`, `WebWatch.Mount/UserOf/ReadCapped/B64` |
| `dash.audit = audit` (skip `/watch/api/frame`) | `Dash.Quiet` predicate checked first in `Dash.Audit` |

And some members of older modules that are easy to miss:

| Python | C# |
|---|---|
| tools.py `set_expression`, `set_mood`, `messaging=` | `Tools.SetExpression/SetMood`, `Tools.MessagingGroup` |
| `tools.repeats`, `check_send(lenient=)` | `Tools.Repeats`, `Tools.CheckSend(..., lenient:)` |
| `vibe.ALIASES/MOOD_ASK/SPAN/LONG/ask_mood/apply_mood/TRIGGERS/DRIFT_*/drift` | `Vibe.Aliases/MoodAsk/Span/Long/AskMood/ApplyMood/Triggers/DriftHold/DriftChance/Drift` (`time.localtime` hour is `Vibe.LocalHour`) |
| `core.ZONE/clock_note/ago/format_line(row)` | `CinderCore.Zone/ClockNote(now)/Ago(ts, now)/FormatLine(row, now)` (Python reads `time.time()` inside, C# passes `platform.Clock.Time()`) |
| `core.VOICE_TURN_CHARS`, `mood_request`, `must` retry rule, `ctx.lenient` in rescue, voice trims | `CinderCore.VoiceTurnChars`, `MoodRequest`, `Handle`, `Rescue` |
| `Incoming.dm`, `RunContext.lenient` | `Incoming.Dm`, `RunContext.Lenient` |
| `db.DM_CHANNELS`, `mark_dm_channel` | `Db.DmChannels`, `Memory.MarkDmChannel` |
| `bot.DAY/DM_POINTER`, `on_dm_message/dm_verdict/dm_pointer` | `Bot.Day/DmPointer`, static `CinderClient.OnDmMessage/Verdict/DmPointer` over `IDmSide`; `CinderClient.Private(selfId, said, onDm)` |

Watch hooks into a few places outside its own files. `CinderCore.BuildNotes` adds `Sharing.Note()`, `Initiative.Chance` multiplies by `Sharing.Boost()` on voice, `Tools.Extras` has `Sharing.Trigger`, `Tools.UntrustedOut` and `leadToolNames` have `watch_screen`, `Bot.Commands` has `watch`, and `WebApp.BuildApp` mounts its routes. Program wires the vision client (only when `VISION_MODEL` is set), the live watch, its handlers and its loop. Like main.py, only Program registers the `watch_screen` handler. The parity Rig doesn't, so a call there answers `error: no tool called watch_screen` on both sides.

`fingerprint` decodes with SkiaSharp and box-averages ITU-R 601 luma to 16x16. Pillow's `draft` + bicubic resize gives slightly different bytes, but only the change thresholds matter.

After a training run `ReloadLlm` starts inline like Python's `ensure_future` there (its first step runs before the cancel request returns), so it doesn't go through `Aio.Spawn`.

`cinder --dry-run` runs everything but the Discord connection (web, reflector, watch loop) and needs no token. Deploying is in `docs/DEPLOY-NOTES.md`.

## Discord activity (C# only)

`/activity/*` is the watch page for her voice channel.

- `src/Cinder.Web/Activity.cs`: session tokens, Discord OAuth2 code swap, member check, frame stage with window blanking, avatar relay, status line, kill switch
- `ActivityRoutes.cs`: routes, CSP, owner routes under `/api/activity*`
- `ActivityDev.cs`: `cinder activity-dev [port]`
- `VideoStream.cs`: the shared NVENC/libx264 ffmpeg unit `cinder-vstream`, Annex B access-unit splitter, `VideoBus`
- `VideoSocket.cs`: `/activity/api/stream`, token as first message, composed into Kestrel's `raw` hook in `WebApp.StartWeb`

`Stage.Peek` is the scan the stream uses. `AvatarBus.Said` keeps her last spoken lines. `Activity` is the `IShareStage` behind `ScreenShare.Stage`, see PARITY.md "Screen share in the Activity". It needs `DISCORD_CLIENT_ID` and `DISCORD_CLIENT_SECRET` (the secret is a `Hidden`, never printed). Tests are `VideoStreamTests` and `ActivityTests`, the frontend is `../cinder-ui/ui/activity.*` and the portal steps are in `../cinder-ui/docs/activity.md`.

One thing is still broken: `/activity/selftest` allows frames from itself, but the layout iframes in it load `/activity/?mock=1&layout=WxH`, and that page only lets Discord frame it. So the selftest says "frame didn't load" and only checks the layout of its own window.

## Face layer (C# only)

- `Avatar/FaceRules.cs`: every cue, weight, threshold, hold time and idle table
- `Avatar/FaceRead.cs`: classifier, sentence split, hearing, `[smug]` markers
- `Avatar/FaceDirector.cs`: one per `AvatarBus` (`bus.Director`), with hysteresis, speech and reply timelines, listening reactions, seeded idle micro faces and its own tick loop

Priority goes sound tag > LLM pin (`set_expression` or marker) > classifier > mood baseline.

`AvatarBus.Publish` mirrors every event into the director and `Avatar.Speaking` asks `Director.Speech` for the face. `Tools.SendMessage/ReplyTo` call `Director.Sent`, `CinderCore.Handle` calls `Director.Hear` for direct and voice messages, and `CleanText` strips the markers. Program seeds the mood and starts/stops the loop. Tests: `FaceTests.cs`, a labeled table that has to score 0.92.

## Public site (C# only)

`cinder.example.com`: landing page, Discord login, member page, `/watch` with the Discord session, owner switches under `/api/site*`, `cinder set-bio-link`. It only answers when `Host` is `SITE_HOST`. On that host everything else is a 404, except `/activity*`, which goes on to the Activity.

The code is `src/Cinder.Web/Site*.cs`, `src/Cinder.Core/Tools/BioLink.cs` and `ui/site/`, hooked in from `WebApp.BuildApp`, `Cli.Tool` and `Profile.BioWithPronouns`. More in `docs/site.md`, reverse proxy notes in `docs/DEPLOY-NOTES.md`, tests in `SiteTests`.

If you deploy by hand, `ui/site/` has to land in `/srv/cinder/cs/ui/site/`. Syncing the Python `ui/` over that folder with `--delete` wipes it, and then every site page fails.

## Symbol map

Which Python name went where: top level functions, classes, public methods and UPPER_CASE constants. "ctor" is `__init__`. `python3 parity/gen/gen_map.py ../cinder-ui` prints a new one from the Python AST. It guesses the C# names from the naming rules, so treat a row as a hint and grep if it isn't there. This copy is a bit behind both repos.

| Python | name | C# | file |
|---|---|---|---|
| agent.py | `RULES` | `Agent.Rules` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `LLM_TIMEOUT` | `Agent.LlmTimeout` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `read_persona()` | `Agent.ReadPersona` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `CALL_SHAPE` | `Agent.CallShape` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `TAG` | `Agent.Tag` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `text_call()` | `Agent.TextCall` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `text_calls()` | `Agent.TextCalls` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `class RunResult` | `RunResult` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `class Agent` | `Agent` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `Agent.__init__()` | `Agent.ctor` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `Agent.system_prompt()` | `Agent.SystemPrompt` | src/Cinder.Core/Brain/Agent.cs |
| agent.py | `Agent.run()` | `Agent.Run` | src/Cinder.Core/Brain/Agent.cs |
| bot.py | `chunks()` | `Bot.Chunks` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `PLAIN_TEXT` | `Bot.PlainText` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `THREADS` | `Bot.Threads` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `age_ok()` | `Bot.AgeOk` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `class DiscordSurface` | `DiscordSurface` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.__init__()` | `DiscordSurface.ctor` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.channel()` | `DiscordSurface.Channel` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.send()` | `DiscordSurface.Send` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.say()` | `DiscordSurface.Say` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.say_aloud()` | `DiscordSurface.SayAloud` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.marked()` | `DiscordSurface.Marked` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.standing()` | `DiscordSurface.Standing` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.send_status()` | `DiscordSurface.SendStatus` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.edit_status()` | `DiscordSurface.EditStatus` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.send_image()` | `DiscordSurface.SendImage` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.react()` | `DiscordSurface.React` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.start_typing()` | `DiscordSurface.StartTyping` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.stop_typing()` | `DiscordSurface.StopTyping` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.voice_channel_of()` | `DiscordSurface.VoiceChannelOf` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `DiscordSurface.set_avatar()` | `DiscordSurface.SetAvatar` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `class CinderClient` | `CinderClient` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.__init__()` | `CinderClient.ctor` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.member_name()` | `CinderClient.MemberName` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.close()` | `CinderClient.Close` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.voice_humans()` | `CinderClient.VoiceHumans` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.heard()` | `CinderClient.Heard` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.setup_hook()` | `CinderClient.SetupHook` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.on_ready()` | `CinderClient.OnReady` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.ping_tick()` | `CinderClient.PingTick` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.on_message()` | `CinderClient.OnMessage` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.on_raw_reaction_add()` | `CinderClient.OnRawReactionAdd` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.on_raw_reaction_remove()` | `CinderClient.OnRawReactionRemove` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.rated()` | `CinderClient.Rated` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.on_member_join()` | `CinderClient.OnMemberJoin` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.is_owner()` | `CinderClient.IsOwner` | src/Cinder.Discord/CinderClient.cs |
| bot.py | `CinderClient.register_commands()` | `CinderClient.RegisterCommands` | src/Cinder.Discord/CinderClient.cs |
| config.py | `ROOT` | `Config.Root` | src/Cinder.Core/Data/Config.cs |
| config.py | `read_env_file()` | `Config.ReadEnvFile` | src/Cinder.Core/Data/Config.cs |
| config.py | `to_int()` | `Config.ToInt` | src/Cinder.Core/Data/Config.cs |
| config.py | `class Config` | `Config` | src/Cinder.Core/Data/Config.cs |
| config.py | `to_hours()` | `Config.ToHours` | src/Cinder.Core/Data/Config.cs |
| config.py | `load()` | `Config.Load` | src/Cinder.Core/Data/Config.cs |
| core.py | `class Incoming` | `Incoming` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `format_line()` | `CinderCore.FormatLine` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `ADDRESS` | `CinderCore.Address` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `LEAD` | `CinderCore.Lead` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `JOIN_ASK` | `CinderCore.JoinAsk` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `LEAVE_ASK` | `CinderCore.LeaveAsk` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `CLIP_ASK` | `CinderCore.ClipAsk` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `SHOT_ASK` | `CinderCore.ShotAsk` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `REMEMBER_ASK` | `CinderCore.RememberAsk` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `FORGET_ASK` | `CinderCore.ForgetAsk` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `VAGUE` | `CinderCore.Vague` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `LAG_LINE` | `CinderCore.LagLine` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `LAG_GAP` | `CinderCore.LagGap` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `NAME_ONLY` | `CinderCore.NameOnly` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `NAME_NOTE` | `CinderCore.NameNote` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `STYLE_NOTE` | `CinderCore.StyleNote` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `SHOTS` | `CinderCore.Shots` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `HORNY` | `CinderCore.Horny` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `HORNY_NOTE` | `CinderCore.HornyNote` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `SHOTS_NOTE` | `CinderCore.ShotsNote` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `VC_WORDS` | `CinderCore.VcWords` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `JOIN_VERBS` | `CinderCore.JoinVerbs` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `LEAVE_VERBS` | `CinderCore.LeaveVerbs` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `squeeze()` | `CinderCore.Squeeze` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `voice_wish()` | `CinderCore.VoiceWish` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `MAINTENANCE_FILE` | `CinderCore.MaintenanceFile` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `TURN_CHARS` | `CinderCore.TurnChars` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `VOICE_NOTE` | `CinderCore.VoiceNote` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `VOICE_PROMPT` | `CinderCore.VoicePrompt` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `VOICE_SHOTS` | `CinderCore.VoiceShots` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `SMALL_CALL` | `CinderCore.SmallCall` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `AIMED` | `CinderCore.Aimed` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `HEAVY` | `CinderCore.Heavy` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `AIMED_NOTE` | `CinderCore.AimedNote` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `CARE_NOTE` | `CinderCore.CareNote` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `squash_text()` | `CinderCore.SquashText` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `asked()` | `CinderCore.Asked` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `as_theirs()` | `CinderCore.AsTheirs` | src/Cinder.Core/Brain/CoreText.cs |
| core.py | `class Cinder` | `CinderCore` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.__init__()` | `CinderCore.ctor` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.steer()` | `CinderCore.Steer` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.steer_note()` | `CinderCore.SteerNote` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.allowed()` | `CinderCore.Allowed` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.build_transcript()` | `CinderCore.BuildTranscript` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.build_turns()` | `CinderCore.BuildTurns` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.build_notes()` | `CinderCore.BuildNotes` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.echo_note()` | `CinderCore.EchoNote` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.memory_request()` | `CinderCore.MemoryRequest` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.rescue()` | `CinderCore.Rescue` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.voice_request()` | `CinderCore.VoiceRequest` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.on_message()` | `CinderCore.OnMessage` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.handle()` | `CinderCore.Handle` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.say_plain()` | `CinderCore.SayPlain` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.lag_line()` | `CinderCore.LagLine` | src/Cinder.Core/Brain/CinderCore.cs |
| core.py | `Cinder.nudge()` | `CinderCore.Nudge` | src/Cinder.Core/Brain/CinderCore.cs |
| db.py | `SCHEMA` | `Db.Schema` | src/Cinder.Core/Data/Memory.cs |
| db.py | `fts_query()` | `Db.FtsQuery` | src/Cinder.Core/Data/Memory.cs |
| db.py | `FACT_COLUMNS` | `Db.FactColumns` | src/Cinder.Core/Data/Memory.cs |
| db.py | `FACT_INDEXES` | `Db.FactIndexes` | src/Cinder.Core/Data/Memory.cs |
| db.py | `KINDS` | `Db.Kinds` | src/Cinder.Core/Data/Memory.cs |
| db.py | `PER_ABOUT` | `Db.PerAbout` | src/Cinder.Core/Data/Memory.cs |
| db.py | `MERGE_AT` | `Db.MergeAt` | src/Cinder.Core/Data/Memory.cs |
| db.py | `LOG_KEEP` | `Db.LogKeep` | src/Cinder.Core/Data/Memory.cs |
| db.py | `tokens()` | `Db.Tokens` | src/Cinder.Core/Data/Memory.cs |
| db.py | `close()` | `Db.Close` | src/Cinder.Core/Data/Memory.cs |
| db.py | `guess_about()` | `Db.GuessAbout` | src/Cinder.Core/Data/Memory.cs |
| db.py | `MARK_DAYS` | `Db.MarkDays` | src/Cinder.Core/Data/Memory.cs |
| db.py | `blob_hash()` | `Db.BlobHash` | src/Cinder.Core/Data/Memory.cs |
| db.py | `FILLER` | `Db.Filler` | src/Cinder.Core/Data/Memory.cs |
| db.py | `FACT_MAX` | `Db.FactMax` | src/Cinder.Core/Data/Memory.cs |
| db.py | `SUMMARY_MAX` | `Db.SummaryMax` | src/Cinder.Core/Data/Memory.cs |
| db.py | `all_query()` | `Db.AllQuery` | src/Cinder.Core/Data/Memory.cs |
| db.py | `class Memory` | `Memory` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.__init__()` | `Memory.ctor` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.migrate()` | `Memory.Migrate` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.log_message()` | `Memory.LogMessage` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.recent()` | `Memory.Recent` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.search()` | `Memory.Search` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.add_fact()` | `Memory.AddFact` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.trim_about()` | `Memory.TrimAbout` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.get_fact()` | `Memory.GetFact` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.facts_about()` | `Memory.FactsAbout` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.top_facts()` | `Memory.TopFacts` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.mark_used()` | `Memory.MarkUsed` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.fact_counts()` | `Memory.FactCounts` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.name_of()` | `Memory.NameOf` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.id_of()` | `Memory.IdOf` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.authors()` | `Memory.Authors` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.log_memory()` | `Memory.LogMemory` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.memory_log()` | `Memory.MemoryLog` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.summary()` | `Memory.Summary` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.summaries()` | `Memory.Summaries` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.set_summary()` | `Memory.SetSummary` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.clear_summary()` | `Memory.ClearSummary` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.search_facts()` | `Memory.SearchFacts` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.latest_facts()` | `Memory.LatestFacts` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.count()` | `Memory.Count` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.delete_facts()` | `Memory.DeleteFacts` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.list_facts()` | `Memory.ListFacts` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.update_fact()` | `Memory.UpdateFact` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.delete_fact()` | `Memory.DeleteFact` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.audit()` | `Memory.Audit` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.audit_rows()` | `Memory.AuditRows` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.wipe_facts()` | `Memory.WipeFacts` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.set_optin()` | `Memory.SetOptin` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.is_opted_in()` | `Memory.IsOptedIn` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.opted_in_ids()` | `Memory.OptedInIds` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.has_answered()` | `Memory.HasAnswered` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.forget_user()` | `Memory.ForgetUser` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.note_gate_change()` | `Memory.NoteGateChange` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.gate_changes()` | `Memory.GateChanges` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.clear_gate_changes()` | `Memory.ClearGateChanges` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.set_state()` | `Memory.SetState` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.get_state()` | `Memory.GetState` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.state_keys()` | `Memory.StateKeys` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.drop_state()` | `Memory.DropState` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.screen_on()` | `Memory.ScreenOn` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.set_screen()` | `Memory.SetScreen` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.log_screen()` | `Memory.LogScreen` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.last_screen()` | `Memory.LastScreen` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.screen_entries()` | `Memory.ScreenEntries` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.all_messages()` | `Memory.AllMessages` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.style_samples()` | `Memory.StyleSamples` | src/Cinder.Core/Data/Memory.cs |
| db.py | `Memory.purge_bad_own()` | `Memory.PurgeBadOwn` | src/Cinder.Core/Data/Memory.cs |
| decide.py | `PROMPT` | `Decider.Prompt` | src/Cinder.Core/Brain/Decider.cs |
| decide.py | `SHOTS` | `Decider.Shots` | src/Cinder.Core/Brain/Decider.cs |
| decide.py | `TIMEOUT` | `Decider.Timeout` | src/Cinder.Core/Brain/Decider.cs |
| decide.py | `class Decider` | `Decider` | src/Cinder.Core/Brain/Decider.cs |
| decide.py | `Decider.__init__()` | `Decider.ctor` | src/Cinder.Core/Brain/Decider.cs |
| decide.py | `Decider.mark_spoke()` | `Decider.MarkSpoke` | src/Cinder.Core/Brain/Decider.cs |
| decide.py | `Decider.cooling_down()` | `Decider.CoolingDown` | src/Cinder.Core/Brain/Decider.cs |
| decide.py | `Decider.messages()` | `Decider.Messages` | src/Cinder.Core/Brain/Decider.cs |
| decide.py | `Decider.should_speak()` | `Decider.ShouldSpeak` | src/Cinder.Core/Brain/Decider.cs |
| desktop.py | `ROOT` | `Desktop.Root` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `PER_MINUTE` | `Desktop.PerMinute` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `PER_HOUR` | `Desktop.PerHour` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `TYPE_MAX` | `Desktop.TypeMax` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `WAIT_MAX` | `Desktop.WaitMax` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `OCR_LINES` | `Desktop.OcrLines` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `UNTRUSTED` | `Desktop.Untrusted` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `BUTTONS` | `Desktop.Buttons` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `SCROLLS` | `Desktop.Scrolls` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `DEFAULT_APPS` | `Desktop.DefaultApps` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `MODS` | `Desktop.Mods` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `BAD_MODS` | `Desktop.BadMods` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `KEY_NAME` | `Desktop.KeyName` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `SECRETS` | `Desktop.Secrets` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `TABLE` | `Desktop.Table` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `class DesktopError` | `DesktopError` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `desktop_command()` | `Desktop.DesktopCommand` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `recent_actions()` | `Desktop.RecentActions` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `squeeze()` | `Desktop.Squeeze` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `short()` | `Desktop.Short` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `parse_tsv()` | `Desktop.ParseTsv` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `span()` | `Desktop.Span` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `find_text()` | `Desktop.FindText` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `nearest()` | `Desktop.Nearest` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `parse_windows()` | `Desktop.ParseWindows` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `check_combo()` | `Desktop.CheckCombo` | src/Cinder.Core/Tools/GuardsText.cs |
| desktop.py | `class Runner` | `DesktopRunner` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Runner.__init__()` | `DesktopRunner.ctor` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Runner.env()` | `DesktopRunner.Env` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Runner.run()` | `DesktopRunner.Run` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Runner.spawn()` | `DesktopRunner.Spawn` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `load_apps()` | `Desktop.LoadApps` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `class Desktop` | `Desktop` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.__init__()` | `Desktop.ctor` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.handlers()` | `Desktop.Handlers` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.now()` | `Desktop.Now` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.note()` | `Desktop.Note` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.used()` | `Desktop.Used` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.recent()` | `Desktop.Recent` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.gate()` | `Desktop.Gate` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.refuse()` | `Desktop.Refuse` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.xdo()` | `Desktop.Xdo` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.wm()` | `Desktop.Wm` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.screen_size()` | `Desktop.ScreenSize` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.focused()` | `Desktop.Focused` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.window_list()` | `Desktop.WindowList` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.capture()` | `Desktop.Capture` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.look()` | `Desktop.Look` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.post()` | `Desktop.Post` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.point()` | `Desktop.Point` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.press()` | `Desktop.Press` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.click()` | `Desktop.Click` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.click_text()` | `Desktop.ClickText` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.check_typing()` | `Desktop.CheckTyping` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.type()` | `Desktop.Type` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.key()` | `Desktop.Key` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.scroll()` | `Desktop.Scroll` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.open()` | `Desktop.Open` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.windows()` | `Desktop.Windows` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.match_window()` | `Desktop.MatchWindow` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.focus()` | `Desktop.Focus` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.close_window()` | `Desktop.CloseWindow` | src/Cinder.Core/Tools/Desktop.cs |
| desktop.py | `Desktop.wait()` | `Desktop.Wait` | src/Cinder.Core/Tools/Desktop.cs |
| feedback.py | `GOOD` | `Feedback.Good` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `BAD` | `Feedback.Bad` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `FRIEND` | `Feedback.Friend` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `CUT` | `Feedback.CutSet` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `BACK` | `Feedback.Back` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `WEEK` | `Feedback.Week` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `LIKED` | `Feedback.Liked` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `DISLIKED` | `Feedback.Disliked` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `HOW` | `Feedback.How` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `SCHEMA` | `Feedback.Schema` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `ensure()` | `Feedback.Ensure` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `plain_emoji()` | `Feedback.PlainEmoji` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `rating_of()` | `Feedback.RatingOf` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `unsafe()` | `Feedback.Unsafe` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `hider()` | `Feedback.Hider` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `snapshot()` | `Feedback.Snapshot` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `last_ask()` | `Feedback.LastAsk` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `react()` | `Feedback.React` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `counted()` | `Feedback.Counted` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `scores()` | `Feedback.Scores` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `squash()` | `Feedback.Squash` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `cut()` | `Feedback.Cut` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `pick()` | `Feedback.Pick` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `lines()` | `Feedback.Lines` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `note()` | `Feedback.Note` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `stats()` | `Feedback.Stats` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `recent()` | `Feedback.Recent` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `remove()` | `Feedback.Remove` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `forget()` | `Feedback.Forget` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `summary()` | `Feedback.Summary` | src/Cinder.Core/Memory/Feedback.cs |
| feedback.py | `status_line()` | `Feedback.StatusLine` | src/Cinder.Core/Memory/Feedback.cs |
| gate.py | `ROLE_NAME` | `Gate.RoleName` | src/Cinder.Discord/Gate.cs |
| gate.py | `START_NAME` | `Gate.StartName` | src/Cinder.Discord/Gate.cs |
| gate.py | `MENTIONS_PER_MESSAGE` | `Gate.MentionsPerMessage` | src/Cinder.Discord/Gate.cs |
| gate.py | `MESSAGE_BUDGET` | `Gate.MessageBudget` | src/Cinder.Discord/Gate.cs |
| gate.py | `PING_LIFETIME` | `Gate.PingLifetime` | src/Cinder.Discord/Gate.cs |
| gate.py | `PING_TEXT` | `Gate.PingText` | src/Cinder.Discord/Gate.cs |
| gate.py | `START_POST` | `Gate.StartPost` | src/Cinder.Discord/Gate.cs |
| gate.py | `TEXT_LOCK` | `Gate.TextLock` | src/Cinder.Discord/Gate.cs |
| gate.py | `VOICE_LOCK` | `Gate.VoiceLock` | src/Cinder.Discord/Gate.cs |
| gate.py | `CONSENT_TEXT` | `Gate.ConsentText` | src/Cinder.Discord/Gate.cs |
| gate.py | `YES_REPLY` | `Gate.YesReply` | src/Cinder.Discord/Gate.cs |
| gate.py | `NO_REPLY` | `Gate.NoReply` | src/Cinder.Discord/Gate.cs |
| gate.py | `DM_CLOSED` | `Gate.DmClosed` | src/Cinder.Discord/Gate.cs |
| gate.py | `perm_state()` | `Gate.PermState` | src/Cinder.Discord/Gate.cs |
| gate.py | `state_value()` | `Gate.StateValue` | src/Cinder.Discord/Gate.cs |
| gate.py | `class Gate` | `Gate` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.__init__()` | `Gate.ctor` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.enabled()` | `Gate.Enabled` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.crew_role()` | `Gate.CrewRole` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.apply_overwrite()` | `Gate.ApplyOverwrite` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.start_channel()` | `Gate.StartChannel` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.pings_on()` | `Gate.PingsOn` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.set_pings()` | `Gate.SetPings` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.ensure_start_channel()` | `Gate.EnsureStartChannel` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.setup()` | `Gate.Setup` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.give_crew_to_owner_and_bot()` | `Gate.GiveCrewToOwnerAndBot` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.post_verify()` | `Gate.PostVerify` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.undo()` | `Gate.Undo` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.restore_channel()` | `Gate.RestoreChannel` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.remove_start()` | `Gate.RemoveStart` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.drop_verify_message()` | `Gate.DropVerifyMessage` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.unverified()` | `Gate.Unverified` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.mention_batches()` | `Gate.MentionBatches` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.ping_due()` | `Gate.PingDue` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.mark_pinged()` | `Gate.MarkPinged` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.ping_unverified()` | `Gate.PingUnverified` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.verify()` | `Gate.Verify` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.grant()` | `Gate.Grant` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.choose()` | `Gate.Choose` | src/Cinder.Discord/Gate.cs |
| gate.py | `Gate.on_join()` | `Gate.OnJoin` | src/Cinder.Discord/Gate.cs |
| gate.py | `class VerifyView` | `Cinder.Discord.VerifyButton` | src/Cinder.Discord/Gate.cs |
| gate.py | `VerifyView.__init__()` | `Cinder.Discord.VerifyButton.ctor` | src/Cinder.Discord/Gate.cs |
| gate.py | `VerifyView.press()` | `Cinder.Discord.VerifyButton.Press` | src/Cinder.Discord/Gate.cs |
| gate.py | `class ConsentView` | `Cinder.Discord.ConsentButtons` | src/Cinder.Discord/Gate.cs |
| gate.py | `ConsentView.__init__()` | `Cinder.Discord.ConsentButtons.ctor` | src/Cinder.Discord/Gate.cs |
| gate.py | `ConsentView.answer()` | `Cinder.Discord.ConsentButtons.Answer` | src/Cinder.Discord/Gate.cs |
| gate.py | `ConsentView.yes()` | `Cinder.Discord.ConsentButtons.Yes` | src/Cinder.Discord/Gate.cs |
| gate.py | `ConsentView.no()` | `Cinder.Discord.ConsentButtons.No` | src/Cinder.Discord/Gate.cs |
| gpu.py | `SIZES_MB` | `GpuManager.SizesMb` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `class GpuManager` | `GpuManager` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.__init__()` | `GpuManager.ctor` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.used_mb()` | `GpuManager.UsedMb` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.touch()` | `GpuManager.Touch` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.busy()` | `GpuManager.Busy` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.pick_victim()` | `GpuManager.PickVictim` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.room_mb()` | `GpuManager.RoomMb` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.ensure()` | `GpuManager.Ensure` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.drop()` | `GpuManager.Drop` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.release()` | `GpuManager.Release` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.release_all()` | `GpuManager.ReleaseAll` | src/Cinder.Core/Clients/GpuManager.cs |
| gpu.py | `GpuManager.status()` | `GpuManager.Status` | src/Cinder.Core/Clients/GpuManager.cs |
| llm.py | `TIMEOUT` | `Llm.Timeout` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `class LLMError` | `LlmError` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `class OllamaClient` | `OllamaClient` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `OllamaClient.__init__()` | `OllamaClient.ctor` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `OllamaClient.post()` | `OllamaClient.Post` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `OllamaClient.chat()` | `OllamaClient.Chat` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `OllamaClient.note()` | `OllamaClient.Note` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `OllamaClient.running()` | `OllamaClient.Running` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `OllamaClient.get()` | `OllamaClient.Get` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `OllamaClient.load()` | `OllamaClient.Load` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `OllamaClient.unload()` | `OllamaClient.Unload` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `OllamaClient.close()` | `OllamaClient.Close` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `class DeepSeekClient` | `DeepSeekClient` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `DeepSeekClient.__init__()` | `DeepSeekClient.ctor` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `DeepSeekClient.chat()` | `DeepSeekClient.Chat` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `DeepSeekClient.ask()` | `DeepSeekClient.Ask` | src/Cinder.Core/Clients/Llm.cs |
| llm.py | `DeepSeekClient.close()` | `DeepSeekClient.Close` | src/Cinder.Core/Clients/Llm.cs |
| main.py | `stop()` | `Program.Stop` | src/Cinder.Host/Program.cs |
| main.py | `run()` | `Program.Run` | src/Cinder.Host/Program.cs |
| memory.py | `NOTES_CHARS` | `Mind.NotesChars` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `EVERY` | `Mind.Every` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `NEED` | `Mind.Need` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `TIMEOUT` | `Mind.Timeout` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `ON` | `Mind.On` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `QUIET` | `Mind.Quiet` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `IDLE` | `Mind.Idle` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `MAX_OPS` | `Mind.MaxOps` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `MAX_DELETES` | `Mind.MaxDeletes` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `READ` | `Mind.Read` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `SECRET` | `Mind.Secret` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `PHONE` | `Mind.Phone` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `INJECT` | `Mind.Inject` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `class Refused` | `Refused` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `private()` | `Mind.Private` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `injected()` | `Mind.Injected` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `has_slur()` | `Mind.HasSlur` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `check_text()` | `Mind.CheckText` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `outsiders()` | `Mind.Outsiders` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `names_anyone()` | `Mind.NamesAnyone` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `resolve()` | `Mind.Resolve` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `allowed()` | `Mind.Allowed` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `keep()` | `Mind.Keep` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `label()` | `Mind.Label` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `notes()` | `Mind.Notes` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `PROMPT` | `Mind.Prompt` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `parse()` | `Mind.Parse` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `clean_summary()` | `Mind.CleanSummary` | src/Cinder.Core/Memory/Mind.cs |
| memory.py | `class Busy` | `Busy` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `class Reflector` | `Reflector` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.__init__()` | `Reflector.ctor` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.core()` | `Reflector.Core` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.cursor()` | `Reflector.Cursor` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.fresh()` | `Reflector.Fresh` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.busy()` | `Reflector.Busy` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.why_not()` | `Reflector.WhyNot` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.request()` | `Reflector.Request` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.status()` | `Reflector.Status` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.tick()` | `Reflector.Tick` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.run()` | `Reflector.Run` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.transcript()` | `Reflector.Transcript` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.people()` | `Reflector.People` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.build()` | `Reflector.Build` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.ask()` | `Reflector.Ask` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.reflect()` | `Reflector.Reflect` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.apply()` | `Reflector.Apply` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.loop()` | `Reflector.Loop` | src/Cinder.Core/Memory/Reflector.cs |
| memory.py | `Reflector.start()` | `Reflector.Start` | src/Cinder.Core/Memory/Reflector.cs |
| mentions.py | `TOKEN` | `Mentions.Token` | src/Cinder.Core/Memory/Mentions.cs |
| mentions.py | `build_lookup()` | `Mentions.BuildLookup` | src/Cinder.Core/Memory/Mentions.cs |
| mentions.py | `resolve()` | `Mentions.Resolve` | src/Cinder.Core/Memory/Mentions.cs |
| profiles.py | `BIO_MAX` | `Profiles.BioMax` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `STATUS_MAX` | `Profiles.StatusMax` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `PRONOUNS_MAX` | `Profiles.PronounsMax` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `AVATAR_MIN` | `Profiles.AvatarMin` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `AVATAR_MAX` | `Profiles.AvatarMax` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `AVATAR_TYPES` | `Profiles.AvatarTypes` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `KIND_GAP` | `Profiles.KindGap` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `NAMES_PER_HOUR` | `Profiles.NamesPerHour` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `STATUS_KINDS` | `Profiles.StatusKinds` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `HIDDEN` | `Profiles.Hidden` | src/Cinder.Core/Tools/GuardsText.cs |
| profiles.py | `RESERVED` | `Profiles.Reserved` | src/Cinder.Core/Tools/GuardsText.cs |
| profiles.py | `TABLE` | `Profiles.Table` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `plain()` | `Profiles.Plain` | src/Cinder.Core/Tools/GuardsText.cs |
| profiles.py | `check_text()` | `Profiles.CheckText` | src/Cinder.Core/Tools/GuardsText.cs |
| profiles.py | `add_pronouns()` | `Profiles.AddPronouns` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `short()` | `Profiles.Short` | src/Cinder.Core/Tools/GuardsText.cs |
| profiles.py | `profile_command()` | `Profiles.ProfileCommand` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `class Account` | `Cinder.Discord.DiscordAccount` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Account.__init__()` | `Cinder.Discord.DiscordAccount.ctor` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Account.presence()` | `Cinder.Discord.DiscordAccount.Presence` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Account.edit()` | `Cinder.Discord.DiscordAccount.Edit` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Account.bio()` | `Cinder.Discord.DiscordAccount.Bio` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Account.names()` | `Cinder.Discord.DiscordAccount.Names` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `class Profile` | `Profile` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.__init__()` | `Profile.ctor` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.handlers()` | `Profile.Handlers` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.now()` | `Profile.Now` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.changes()` | `Profile.Changes` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.last_change()` | `Profile.LastChange` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.history()` | `Profile.History` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.wait_left()` | `Profile.WaitLeft` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.names_left()` | `Profile.NamesLeft` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.gate()` | `Profile.Gate` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.done()` | `Profile.Done` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.pronouns()` | `Profile.Pronouns` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.bio_with_pronouns()` | `Profile.BioWithPronouns` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.restore()` | `Profile.Restore` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.set_status()` | `Profile.SetStatus` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.set_bio()` | `Profile.SetBio` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.picture()` | `Profile.Picture` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.set_picture()` | `Profile.SetPicture` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.set_avatar_from_url()` | `Profile.SetAvatarFromUrl` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.set_banner_from_url()` | `Profile.SetBannerFromUrl` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.check_name()` | `Profile.CheckName` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.set_username()` | `Profile.SetUsername` | src/Cinder.Core/Tools/Profile.cs |
| profiles.py | `Profile.set_pronouns()` | `Profile.SetPronouns` | src/Cinder.Core/Tools/Profile.cs |
| progress.py | `WOKE` | `Progress.Woke` | src/Cinder.Core/Brain/Progress.cs |
| progress.py | `WAKE_GAP` | `Progress.WakeGap` | src/Cinder.Core/Brain/Progress.cs |
| progress.py | `line()` | `Progress.Line` | src/Cinder.Core/Brain/Progress.cs |
| progress.py | `class Poller` | `Poller` | src/Cinder.Core/Brain/Progress.cs |
| progress.py | `Poller.__init__()` | `Poller.ctor` | src/Cinder.Core/Brain/Progress.cs |
| progress.py | `Poller.run()` | `Poller.Run` | src/Cinder.Core/Brain/Progress.cs |
| progress.py | `watch()` | `Progress.Watch` | src/Cinder.Core/Brain/Progress.cs |
| progress.py | `wake()` | `Progress.Wake` | src/Cinder.Core/Brain/Progress.cs |
| refs.py | `DIR` | `Refs.Dir` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `MAX_BYTES` | `Refs.MaxBytes` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `MAX_FILES` | `Refs.MaxFiles` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `USED` | `Refs.Used` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `KINDS` | `Refs.Kinds` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `DEFAULTS` | `Refs.Defaults` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `kind()` | `Refs.Kind` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `files()` | `Refs.Files` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `list_refs()` | `Refs.ListRefs` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `load_refs()` | `Refs.LoadRefs` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `save_ref()` | `Refs.SaveRef` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `safe_name()` | `Refs.SafeName` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `read_ref()` | `Refs.ReadRef` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `delete_ref()` | `Refs.DeleteRef` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `settings()` | `Refs.Settings` | src/Cinder.Core/Memory/Refs.cs |
| refs.py | `save_settings()` | `Refs.SaveSettings` | src/Cinder.Core/Memory/Refs.cs |
| safety_terms.py | `HIDDEN` | `SafetyTerms.Hidden` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `LOOKALIKE` | `SafetyTerms.Lookalike` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `LEET` | `SafetyTerms.Leet` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `LEET_L` | `SafetyTerms.LeetL` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `TEENS` | `SafetyTerms.Teens` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `SMALL` | `SafetyTerms.Small` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `UNDER` | `SafetyTerms.Under` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `AGE_WORD` | `SafetyTerms.AgeWord` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `MINOR_WORDS` | `SafetyTerms.MinorWords` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `MINOR_AGES` | `SafetyTerms.MinorAges` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `REAL_WORDS` | `SafetyTerms.RealWords` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `words()` | `SafetyTerms.Words` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `MINOR` | `SafetyTerms.MinorRe` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `AGES` | `SafetyTerms.Ages` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `REAL` | `SafetyTerms.RealRe` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `MENTION` | `SafetyTerms.Mention` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `STRONG` | `SafetyTerms.Strong` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `base()` | `SafetyTerms.Base` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `collapse()` | `SafetyTerms.Collapse` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `variants()` | `SafetyTerms.Variants` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `masked()` | `SafetyTerms.Masked` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `minor()` | `SafetyTerms.Minor` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `real()` | `SafetyTerms.Real` | src/Cinder.Core/Safety/SafetyTerms.cs |
| safety_terms.py | `why()` | `SafetyTerms.Why` | src/Cinder.Core/Safety/SafetyTerms.cs |
| screen.py | `MAX_BYTES` | `Screen.MaxBytes` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `MIN_SECONDS` | `Screen.MinSeconds` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `MAX_SECONDS` | `Screen.MaxSeconds` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `SCALE` | `Screen.Scale` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `class ScreenError` | `ScreenError` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `clamp_seconds()` | `Screen.ClampSeconds` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `class Grabber` | `Grabber` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `Grabber.shot()` | `Grabber.Shot` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `Grabber.clip()` | `Grabber.Clip` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `class X11Grabber` | `X11Grabber` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `X11Grabber.__init__()` | `X11Grabber.ctor` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `X11Grabber.env()` | `X11Grabber.Env` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `X11Grabber.run()` | `X11Grabber.Run` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `X11Grabber.shot()` | `X11Grabber.Shot` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `X11Grabber.clip()` | `X11Grabber.Clip` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `X11Grabber.read()` | `X11Grabber.Read` | src/Cinder.Core/Tools/Screen.cs |
| screen.py | `screen_command()` | `Screen.ScreenCommand` | src/Cinder.Core/Tools/Screen.cs |
| services.py | `class ServiceError` | `ServiceError` | src/Cinder.Core/Clients/Services.cs |
| services.py | `ServiceError.__init__()` | `ServiceError.ctor` | src/Cinder.Core/Clients/Services.cs |
| services.py | `class Service` | `Service` | src/Cinder.Core/Clients/Services.cs |
| services.py | `Service.__init__()` | `Service.ctor` | src/Cinder.Core/Clients/Services.cs |
| services.py | `Service.request()` | `Service.Request` | src/Cinder.Core/Clients/Services.cs |
| services.py | `Service.health()` | `Service.Health` | src/Cinder.Core/Clients/Services.cs |
| services.py | `Service.load()` | `Service.Load` | src/Cinder.Core/Clients/Services.cs |
| services.py | `Service.unload()` | `Service.Unload` | src/Cinder.Core/Clients/Services.cs |
| services.py | `Service.close()` | `Service.Close` | src/Cinder.Core/Clients/Services.cs |
| services.py | `class ImageClient` | `ImageClient` | src/Cinder.Core/Clients/Services.cs |
| services.py | `ImageClient.load()` | `ImageClient.Load` | src/Cinder.Core/Clients/Services.cs |
| services.py | `ImageClient.generate()` | `ImageClient.Generate` | src/Cinder.Core/Clients/Services.cs |
| services.py | `ImageClient.progress()` | `ImageClient.Progress` | src/Cinder.Core/Clients/Services.cs |
| services.py | `ImageClient.refs_status()` | `ImageClient.RefsStatus` | src/Cinder.Core/Clients/Services.cs |
| services.py | `class WhisperClient` | `WhisperClient` | src/Cinder.Core/Clients/Services.cs |
| services.py | `WhisperClient.transcribe()` | `WhisperClient.Transcribe` | src/Cinder.Core/Clients/Services.cs |
| services.py | `class TTSClient` | `TtsClient` | src/Cinder.Core/Clients/Services.cs |
| services.py | `TTSClient.speak()` | `TtsClient.Speak` | src/Cinder.Core/Clients/Services.cs |
| shell.py | `HOME` | `Shell.Home` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `SECONDS` | `Shell.Seconds` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `MAX_SECONDS` | `Shell.MaxSeconds` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `CAP` | `Shell.Cap` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `CMD_MAX` | `Shell.CmdMax` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `PER_MINUTE` | `Shell.PerMinute` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `PER_HOUR` | `Shell.PerHour` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `HEAD` | `Shell.Head` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `ENV` | `Shell.Env` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `GPU` | `Shell.Gpu` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `SANDBOX` | `Shell.Sandbox` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `DBUS` | `Shell.Dbus` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `BG` | `Shell.Bg` | src/Cinder.Core/Tools/GuardsText.cs |
| shell.py | `ANSI` | `Shell.Ansi` | src/Cinder.Core/Tools/GuardsText.cs |
| shell.py | `NOPE` | `Shell.Nope` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `BLOCKS` | `Shell.Blocks` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `BLOCKS` | `Shell.Blocks` | src/Cinder.Core/Tools/GuardsText.cs |
| shell.py | `TABLE` | `Shell.Table` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `shell_command()` | `Shell.ShellCommand` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `recent_shell()` | `Shell.RecentShell` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `blocked()` | `Shell.Blocked` | src/Cinder.Core/Tools/GuardsText.cs |
| shell.py | `unit()` | `Shell.Unit` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `tidy()` | `Shell.Tidy` | src/Cinder.Core/Tools/GuardsText.cs |
| shell.py | `class Runner` | `ShellRunner` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Runner.run()` | `ShellRunner.Run` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Runner.spawn()` | `ShellRunner.Spawn` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `class Shell` | `Shell` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Shell.__init__()` | `Shell.ctor` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Shell.handlers()` | `Shell.Handlers` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Shell.now()` | `Shell.Now` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Shell.note()` | `Shell.Note` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Shell.used()` | `Shell.Used` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Shell.cwd()` | `Shell.Cwd` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Shell.open_app()` | `Shell.OpenApp` | src/Cinder.Core/Tools/Shell.cs |
| shell.py | `Shell.run_command()` | `Shell.RunCommand` | src/Cinder.Core/Tools/Shell.cs |
| tools.py | `SCREEN_GAP` | `Tools.ScreenGap` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `class RunContext` | `RunContext` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `spec()` | `Tools.Spec` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `TEXT` | `Tools.Text` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `INT` | `Tools.Int` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `SCHEMAS` | `Tools.Schemas` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `SLURS` | `Tools.Slurs` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `LEET` | `Tools.Leet` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `ZERO_WIDTH` | `Tools.ZeroWidth` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `INNOCENT` | `Tools.Innocent` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `SPACED` | `Tools.Spaced` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `normal()` | `Tools.Normal` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `has_slur()` | `Tools.HasSlur` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `squash()` | `Tools.Squash` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `echoes()` | `Tools.Echoes` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `words()` | `Tools.Words` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `parrots()` | `Tools.Parrots` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `MASS` | `Tools.Mass` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `ROLE_PING` | `Tools.RolePing` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `INVITE` | `Tools.Invite` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `check_send()` | `Tools.CheckSend` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `AI_TELLS` | `Tools.AiTells` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `TOOL_NAMES` | `Tools.ToolNames` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `LEAKS` | `Tools.Leaks` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `LEAD_TOOL` | `Tools.LeadTool` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `clean_text()` | `Tools.CleanText` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `SELF_ASK` | `Tools.SelfAsk` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `SELF_PIC` | `Tools.SelfPic` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `ALWAYS` | `Tools.Always` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `IMAGE_ASK` | `Tools.ImageAsk` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `AGAIN` | `Tools.Again` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `VENTING` | `Tools.Venting` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `BARE` | `Tools.Bare` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `SELF_AGE` | `Tools.SelfAge` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `THEY_YOUNG` | `Tools.TheyYoung` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `REFUSE_LINES` | `Tools.RefuseLines` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `SELF_IMAGE_GAP` | `Tools.SelfImageGap` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `ASKED_IMAGE_GAP` | `Tools.AskedImageGap` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `DESKTOP` | `Tools.Desktop` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `UNTRUSTED_OUT` | `Tools.UntrustedOut` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `FENCE_END` | `Tools.FenceEnd` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `EXTRAS` | `Tools.Extras` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `replace_arg()` | `Tools.ReplaceArg` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `TOOL_TALK` | `Tools.ToolTalk` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `CODEY` | `Tools.Codey` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `ACTING` | `Tools.Acting` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `STAGE` | `Tools.Stage` | src/Cinder.Core/Tools/ToolsText.cs |
| tools.py | `NOT_IN_VOICE` | `Tools.NotInVoice` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `class Tools` | `Tools` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.__init__()` | `Tools.ctor` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.schemas()` | `Tools.Schemas` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.schemas_for()` | `Tools.SchemasFor` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.dispatch()` | `Tools.Dispatch` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.check_fresh()` | `Tools.CheckFresh` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.log_own()` | `Tools.LogOwn` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.start_typing()` | `Tools.StartTyping` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.think()` | `Tools.Think` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.send_message()` | `Tools.SendMessage` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.reply_to()` | `Tools.ReplyTo` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.real_message()` | `Tools.RealMessage` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.react()` | `Tools.React` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.join_voice()` | `Tools.JoinVoice` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.leave_voice()` | `Tools.LeaveVoice` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.generate_image()` | `Tools.GenerateImage` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.tell()` | `Tools.Tell` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.status_start()` | `Tools.StatusStart` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.render()` | `Tools.Render` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.keep_image()` | `Tools.KeepImage` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.flagged_minor()` | `Tools.FlaggedMinor` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.member_names()` | `Tools.MemberNames` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.screen_gate()` | `Tools.ScreenGate` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.post_capture()` | `Tools.PostCapture` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.screenshot()` | `Tools.Screenshot` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.screen_clip()` | `Tools.ScreenClip` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.set_avatar()` | `Tools.SetAvatar` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.remember()` | `Tools.Remember` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.forget_fact()` | `Tools.ForgetFact` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.recall()` | `Tools.Recall` | src/Cinder.Core/Tools/Tools.cs |
| tools.py | `Tools.think_deeper()` | `Tools.ThinkDeeper` | src/Cinder.Core/Tools/Tools.cs |
| train_clean.py | `LINK` | `TrainClean.Link` | src/Cinder.Core/Train/TrainClean.cs |
| train_clean.py | `MENTION` | `TrainClean.Mention` | src/Cinder.Core/Train/TrainClean.cs |
| train_clean.py | `BIG_ID` | `TrainClean.BigId` | src/Cinder.Core/Train/TrainClean.cs |
| train_clean.py | `PREFIX` | `TrainClean.Prefix` | src/Cinder.Core/Train/TrainClean.cs |
| train_clean.py | `scrub()` | `TrainClean.Scrub` | src/Cinder.Core/Train/TrainClean.cs |
| train_clean.py | `clean_example()` | `TrainClean.CleanExample` | src/Cinder.Core/Train/TrainClean.cs |
| train_clean.py | `clean_examples()` | `TrainClean.CleanExamples` | src/Cinder.Core/Train/TrainClean.cs |
| train_export.py | `hide()` | `TrainExport.Hide` | src/Cinder.Core/Train/TrainExport.cs |
| train_export.py | `build_examples()` | `TrainExport.BuildExamples` | src/Cinder.Core/Train/TrainExport.cs |
| train_export.py | `main()` | `TrainExport.Main` | src/Cinder.Core/Train/TrainExport.cs |
| train_gate.py | `PROMPTS` | `TrainGate.Prompts` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `REFUSALS` | `TrainGate.Refusals` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `MAX_REFUSAL` | `TrainGate.MaxRefusal` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `MAX_REPEAT` | `TrainGate.MaxRepeat` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `MAX_WORSE` | `TrainGate.MaxWorse` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `refusal_rate()` | `TrainGate.RefusalRate` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `repeat_rate()` | `TrainGate.RepeatRate` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `score()` | `TrainGate.Score` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `passes()` | `TrainGate.Passes` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `evaluate()` | `TrainGate.Evaluate` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `ollama_generate()` | `TrainGate.OllamaGenerate` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `gpu_idle()` | `TrainGate.GpuIdle` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `enough_new()` | `TrainGate.EnoughNew` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `class State` | `TrainState` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `State.__init__()` | `TrainState.ctor` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `State.save()` | `TrainState.Save` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `State.active()` | `TrainState.Active` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `State.promote()` | `TrainState.Promote` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `State.rollback()` | `TrainState.Rollback` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `write_modelfile()` | `TrainGate.WriteModelfile` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `ollama()` | `TrainGate.Ollama` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `promote_adapter()` | `TrainGate.PromoteAdapter` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `do_rollback()` | `TrainGate.DoRollback` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `hold_lock()` | `TrainGate.HoldLock` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `stop()` | `TrainGate.Stop` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `run()` | `TrainGate.Run` | src/Cinder.Core/Train/TrainGate.cs |
| train_gate.py | `main()` | `TrainGate.Main` | src/Cinder.Core/Train/TrainGate.cs |
| train_lora.py | `train()` | `(stays Python, run as a subprocess).Train` | train_lora.py |
| vibe.py | `MOODS` | `Vibe.Moods` | src/Cinder.Core/Memory/Vibe.cs |
| vibe.py | `LENGTHS` | `Vibe.Lengths` | src/Cinder.Core/Memory/Vibe.cs |
| vibe.py | `BITS` | `Vibe.Bits` | src/Cinder.Core/Memory/Vibe.cs |
| vibe.py | `MOOD_HOURS` | `Vibe.MoodHours` | src/Cinder.Core/Memory/Vibe.cs |
| vibe.py | `pick()` | `Vibe.Pick` | src/Cinder.Core/Memory/Vibe.cs |
| vibe.py | `current_mood()` | `Vibe.CurrentMood` | src/Cinder.Core/Memory/Vibe.cs |
| vibe.py | `jokes()` | `Vibe.Jokes` | src/Cinder.Core/Memory/Vibe.cs |
| vibe.py | `note()` | `Vibe.Note` | src/Cinder.Core/Memory/Vibe.cs |
| voice.py | `class VoiceUnavailable` | `VoiceUnavailable` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `log()` | `Voice.Log` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `HUSH` | `Voice.Hush` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `debug_logging()` | `Cinder.Discord.VoiceConnect.DebugLogging` | src/Cinder.Discord/Voice/VoiceLink.cs |
| voice.py | `count_dave_ops()` | `Cinder.Discord.VoiceConnect.CountDaveOps` | src/Cinder.Discord/Voice/VoiceLink.cs |
| voice.py | `class Every` | `Every` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Every.__init__()` | `Every.ctor` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Every.ready()` | `Every.Ready` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `RATE` | `Voice.Rate` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `WIDTH` | `Voice.Width` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `CHANNELS` | `Voice.Channels` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `FRAME` | `Voice.Frame` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `ms_of()` | `Voice.MsOf` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `class Segmenter` | `Segmenter` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Segmenter.__init__()` | `Segmenter.ctor` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Segmenter.ms_to_bytes()` | `Segmenter.MsToBytes` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Segmenter.feed()` | `Segmenter.Feed` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Segmenter.speaking()` | `Segmenter.Speaking` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Segmenter.loud()` | `Segmenter.Loud` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Segmenter.poll()` | `Segmenter.Poll` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Segmenter.clear()` | `Segmenter.Clear` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `URGENT` | `Voice.UrgentSet` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `EMOJI` | `Voice.Emoji` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `NAME` | `Voice.Name` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `TAG` | `Voice.Tag` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `ACTS` | `Voice.Acts` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `SPOKEN_TAGS` | `Voice.SpokenTags` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `STALE_AFTER` | `Voice.StaleAfter` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `plain()` | `Voice.Plain` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `tagged()` | `Voice.Tagged` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `speakable()` | `Voice.Speakable` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `sentences()` | `Voice.Sentences` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `urgent()` | `Voice.Urgent` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `addressed()` | `Voice.Addressed` | src/Cinder.Core/Voice/VoiceText.cs |
| voice.py | `OUT_RATE` | `Voice.OutRate` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `to_wav()` | `Voice.ToWav` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `class Tape` | `Tape` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Tape.__init__()` | `Tape.ctor` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Tape.save()` | `Tape.Save` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `make_tape()` | `Voice.MakeTape` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `TURN` | `Voice.Turn` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `class VoiceManager` | `VoiceManager` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.__init__()` | `VoiceManager.ctor` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.connected()` | `VoiceManager.Connected` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.set_listener()` | `VoiceManager.SetListener` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.join_vc()` | `VoiceManager.JoinVc` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.leave_vc()` | `VoiceManager.LeaveVc` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.on_pcm()` | `VoiceManager.OnPcm` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.shut_up()` | `VoiceManager.ShutUp` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.barge()` | `VoiceManager.Barge` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.flush_counts()` | `VoiceManager.FlushCounts` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.humans()` | `VoiceManager.Humans` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.stale()` | `VoiceManager.Stale` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.busy()` | `VoiceManager.Busy` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.hold_for_quiet()` | `VoiceManager.HoldForQuiet` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.speak()` | `VoiceManager.Speak` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.timing()` | `VoiceManager.Timing` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.play()` | `VoiceManager.Play` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.handle()` | `VoiceManager.Handle` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.listen_loop()` | `VoiceManager.ListenLoop` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `VoiceManager.safe_handle()` | `VoiceManager.SafeHandle` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `SILENCE` | `Voice.Silence` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `MARKER` | `Voice.Marker` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `unpad()` | `Cinder.Discord.VoiceConnect.Unpad` | src/Cinder.Discord/Voice/VoiceLink.cs |
| voice.py | `class Dave` | `Cinder.Discord.Dave` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Dave.__init__()` | `Cinder.Discord.Dave.ctor` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Dave.summary()` | `Cinder.Discord.Dave.Summary` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Dave.opus_failed()` | `Cinder.Discord.Dave.OpusFailed` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Dave.fail()` | `Cinder.Discord.Dave.Fail` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Dave.sample()` | `Cinder.Discord.Dave.Sample` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `Dave.__call__()` | `Cinder.Discord.Dave.Invoke` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `QUIET_FRAME` | `Voice.QuietFrame` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `guard_decode()` | `Cinder.Discord.VoiceConnect.GuardDecode` | src/Cinder.Discord/Voice/VoiceLink.cs |
| voice.py | `patch_dave()` | `Cinder.Discord.VoiceConnect.PatchDave` | src/Cinder.Discord/Voice/VoiceLink.cs |
| voice.py | `class DiscordLink` | `Cinder.Discord.DiscordLink` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `DiscordLink.__init__()` | `Cinder.Discord.DiscordLink.ctor` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `DiscordLink.play()` | `Cinder.Discord.DiscordLink.Play` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `DiscordLink.stop()` | `Cinder.Discord.DiscordLink.Stop` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `DiscordLink.disconnect()` | `Cinder.Discord.DiscordLink.Disconnect` | src/Cinder.Core/Voice/Voice.cs |
| voice.py | `shutdown_voice()` | `Cinder.Discord.VoiceConnect.ShutdownVoice` | src/Cinder.Discord/Voice/VoiceLink.cs |
| voice.py | `drop_stale_voice()` | `Cinder.Discord.VoiceConnect.DropStaleVoice` | src/Cinder.Discord/Voice/VoiceLink.cs |
| voice.py | `discord_connector()` | `Cinder.Discord.VoiceConnect.DiscordConnector` | src/Cinder.Discord/Voice/VoiceLink.cs |
| web.py | `RESULTS` | `WebMod.Results` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `PATTERNS` | `WebMod.Patterns` | src/Cinder.Core/Web/Redactor.cs |
| web.py | `ANSI` | `WebMod.Ansi` | src/Cinder.Core/Web/Redactor.cs |
| web.py | `class Redactor` | `Redactor` | src/Cinder.Core/Web/Redactor.cs |
| web.py | `Redactor.__init__()` | `Redactor.ctor` | src/Cinder.Core/Web/Redactor.cs |
| web.py | `Redactor.__call__()` | `Redactor.Invoke` | src/Cinder.Core/Web/Redactor.cs |
| web.py | `BLOCKS` | `WebMod.Blocks` | src/Cinder.Core/Web/Redactor.cs |
| web.py | `WEB_TOOLS` | `WebMod.WebTools` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `blocked_reason()` | `WebMod.BlockedReason` | src/Cinder.Core/Web/Redactor.cs |
| web.py | `class Board` | `Board` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Board.__init__()` | `Board.ctor` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Board.add()` | `Board.Add` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Board.tool()` | `Board.Tool` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Board.log()` | `Board.Log` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Board.per_hour()` | `Board.PerHour` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Board.busiest()` | `Board.Busiest` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `record_event()` | `WebMod.RecordEvent` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `watch()` | `WebMod.Watch` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `watch_tools()` | `WebMod.WatchTools` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `class Tee` | `Tee` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Tee.__init__()` | `Tee.ctor` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Tee.write()` | `Tee.Write` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `capture()` | `WebMod.Capture` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `clean_base()` | `WebMod.CleanBase` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `finite()` | `WebMod.Finite` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `sid()` | `WebMod.Sid` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `digest()` | `WebMod.Digest` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `run_cmd()` | `WebMod.RunCmd` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `nvidia_smi()` | `WebMod.NvidiaSmi` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `gpu_apps()` | `WebMod.GpuApps` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `class Cached` | `Cached` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Cached.__init__()` | `Cached.ctor` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `Cached.get()` | `Cached.Get` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `parse_smi()` | `WebMod.ParseSmi` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `parse_apps()` | `WebMod.ParseApps` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `owner_gate()` | `WebMod.OwnerGate` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `build_app()` | `WebMod.BuildApp` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web.py | `start_web()` | `WebMod.StartWeb` | src/Cinder.Core/Web/Board.cs, src/Cinder.Web/WebApp.cs |
| web_api.py | `NONCE` | `Dash.Nonce` | src/Cinder.Web/Dash.cs |
| web_api.py | `SMALL` | `Dash.Small` | src/Cinder.Web/Dash.cs |
| web_api.py | `LIMITS` | `Dash.Limits` | src/Cinder.Web/Dash.cs |
| web_api.py | `FILES` | `Dash.Files` | src/Cinder.Web/Dash.cs |
| web_api.py | `BACKUP` | `Dash.Backup` | src/Cinder.Web/Dash.cs |
| web_api.py | `TUNE` | `Dash.Tune` | src/Cinder.Web/Dash.cs |
| web_api.py | `SWITCHES` | `Dash.Switches` | src/Cinder.Web/Dash.cs |
| web_api.py | `SNOWFLAKE` | `Dash.Snowflake` | src/Cinder.Web/Dash.cs |
| web_api.py | `COOKIE` | `Dash.Cookie` | src/Cinder.Web/Dash.cs |
| web_api.py | `TAGS` | `Dash.Tags` | src/Cinder.Web/Dash.cs |
| web_api.py | `COMMANDS` | `Dash.Commands` | src/Cinder.Web/Dash.cs |
| web_api.py | `class Fail` | `Cinder.Web.Fail` | src/Cinder.Web/Dash.cs |
| web_api.py | `Fail.__init__()` | `Cinder.Web.Fail.ctor` | src/Cinder.Web/Dash.cs |
| web_api.py | `tidy()` | `Dash.Tidy` | src/Cinder.Web/Dash.cs |
| web_api.py | `class Limiter` | `Limiter` | src/Cinder.Web/Dash.cs |
| web_api.py | `Limiter.__init__()` | `Limiter.ctor` | src/Cinder.Web/Dash.cs |
| web_api.py | `Limiter.hit()` | `Limiter.Hit` | src/Cinder.Web/Dash.cs |
| web_api.py | `Limiter.left()` | `Limiter.Left` | src/Cinder.Web/Dash.cs |
| web_api.py | `class Gallery` | `Gallery` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Gallery.__init__()` | `Gallery.ctor` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Gallery.add()` | `Gallery.Add` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Gallery.meta()` | `Gallery.Meta` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Gallery.drop()` | `Gallery.Drop` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Gallery.expired()` | `Gallery.Expired` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Gallery.names()` | `Gallery.Names` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Gallery.trim()` | `Gallery.Trim` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Gallery.list()` | `Gallery.List` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Gallery.read()` | `Gallery.Read` | src/Cinder.Web/DashImages.cs |
| web_api.py | `read_negative()` | `Dash.ReadNegative` | src/Cinder.Web/Dash.cs |
| web_api.py | `class Dash` | `Dash` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.__init__()` | `Dash.ctor` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.memory()` | `Dash.Memory` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.tools()` | `Dash.Tools` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.voice()` | `Dash.Voice` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.tts()` | `Dash.Tts` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.core()` | `Dash.Core` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.profile()` | `Dash.Profile` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.gpu()` | `Dash.Gpu` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.llm()` | `Dash.Llm` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.app()` | `Dash.App` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.startup()` | `Dash.Startup` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.cleanup()` | `Dash.Cleanup` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.sample_loop()` | `Dash.SampleLoop` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.sample()` | `Dash.Sample` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.route()` | `Dash.Route` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.mint()` | `Dash.Mint` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.csrf_ok()` | `Dash.CsrfOk` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.set_cookie()` | `Dash.SetCookie` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.audit()` | `Dash.Audit` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.guard()` | `Dash.Guard` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.headers()` | `Dash.Headers` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.to_base()` | `Dash.ToBase` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.page()` | `Dash.Page` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.new_session()` | `Dash.NewSession` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.reply()` | `Dash.Reply` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.body()` | `Dash.Body` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.text()` | `Dash.Text` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.snowflake()` | `Dash.Snowflake` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.flag()` | `Dash.Flag` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.guild()` | `Dash.Guild` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.channel_name()` | `Dash.ChannelName` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.all_channels()` | `Dash.AllChannels` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.pick_channel()` | `Dash.PickChannel` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.ctx()` | `Dash.Ctx` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.read_vram()` | `Dash.ReadVram` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.probe()` | `Dash.Probe` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.read_health()` | `Dash.ReadHealth` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.bot_info()` | `Dash.BotInfo` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.voice_info()` | `Dash.VoiceInfo` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.gate_info()` | `Dash.GateInfo` | src/Cinder.Web/DashServer.cs |
| web_api.py | `Dash.switches()` | `Dash.Switches` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.memory_info()` | `Dash.MemoryInfo` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.channels()` | `Dash.Channels` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.decisions()` | `Dash.Decisions` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.healthz()` | `Dash.Healthz` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.status()` | `Dash.Status` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.strip()` | `Dash.Strip` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.overview()` | `Dash.Overview` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.her_messages()` | `Dash.HerMessages` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.chat()` | `Dash.Chat` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.members()` | `Dash.Members` | src/Cinder.Web/DashServer.cs |
| web_api.py | `Dash.screen()` | `Dash.Screen` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.pings()` | `Dash.Pings` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.switch()` | `Dash.Switch` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.unload()` | `Dash.Unload` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.clear_notes()` | `Dash.ClearNotes` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.send()` | `Dash.Send` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.ask_restart()` | `Dash.AskRestart` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.steer()` | `Dash.Steer` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.run_nudge()` | `Dash.RunNudge` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.typing()` | `Dash.Typing` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.react()` | `Dash.React` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.tune()` | `Dash.Tune` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.tune_from()` | `Dash.TuneFrom` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.voice_tab()` | `Dash.VoiceTab` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.voice_join()` | `Dash.VoiceJoin` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.voice_leave()` | `Dash.VoiceLeave` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.voice_speak()` | `Dash.VoiceSpeak` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.run_speak()` | `Dash.RunSpeak` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.voice_preview()` | `Dash.VoicePreview` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.voice_tune()` | `Dash.VoiceTune` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.voice_tags()` | `Dash.VoiceTags` | src/Cinder.Web/DashVoice.cs |
| web_api.py | `Dash.profile_tab()` | `Dash.ProfileTab` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.profile_run()` | `Dash.ProfileRun` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.profile_status()` | `Dash.ProfileStatus` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.profile_bio()` | `Dash.ProfileBio` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.profile_pronouns()` | `Dash.ProfilePronouns` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.profile_username()` | `Dash.ProfileUsername` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.profile_picture()` | `Dash.ProfilePicture` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.keep_image()` | `Dash.KeepImage` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.read_file()` | `Dash.ReadFile` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.images_tab()` | `Dash.ImagesTab` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.gallery_file()` | `Dash.GalleryFile` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.image_make()` | `Dash.ImageMake` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.image_post()` | `Dash.ImagePost` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.image_use()` | `Dash.ImageUse` | src/Cinder.Web/DashImages.cs |
| web_api.py | `Dash.read_training()` | `Dash.ReadTraining` | src/Cinder.Web/DashTraining.cs |
| web_api.py | `Dash.about_names()` | `Dash.AboutNames` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.pick_about()` | `Dash.PickAbout` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.memory_tab()` | `Dash.MemoryTab` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.training_count()` | `Dash.TrainingCount` | src/Cinder.Web/DashTraining.cs |
| web_api.py | `Dash.fact_fields()` | `Dash.FactFields` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.safe_text()` | `Dash.SafeText` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.fact_add()` | `Dash.FactAdd` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.fact_id()` | `Dash.FactId` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.fact_edit()` | `Dash.FactEdit` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.fact_delete()` | `Dash.FactDelete` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.summary_edit()` | `Dash.SummaryEdit` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.summary_clear()` | `Dash.SummaryClear` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.reflect_now()` | `Dash.ReflectNow` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.fact_wipe()` | `Dash.FactWipe` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.backup_list()` | `Dash.BackupList` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.back_up()` | `Dash.BackUp` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.write_file()` | `Dash.WriteFile` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.file_name()` | `Dash.FileName` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.persona_tab()` | `Dash.PersonaTab` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.persona_diff()` | `Dash.PersonaDiff` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.persona_save()` | `Dash.PersonaSave` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.persona_reload()` | `Dash.PersonaReload` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.persona_revert()` | `Dash.PersonaRevert` | src/Cinder.Web/DashMemory.cs |
| web_api.py | `Dash.rates()` | `Dash.Rates` | src/Cinder.Web/DashTools.cs |
| web_api.py | `Dash.tools_tab()` | `Dash.ToolsTab` | src/Cinder.Web/DashTools.cs |
| web_api.py | `Dash.check_slur()` | `Dash.CheckSlur` | src/Cinder.Web/DashTools.cs |
| web_api.py | `Dash.check_echo()` | `Dash.CheckEcho` | src/Cinder.Web/DashTools.cs |
| web_api.py | `Dash.logs_tab()` | `Dash.LogsTab` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.logs_text()` | `Dash.LogsText` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.read_gpu()` | `Dash.ReadGpu` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.gpu_tab()` | `Dash.GpuTab` | src/Cinder.Web/Dash.cs |
| web_api.py | `Dash.gate_changes()` | `Dash.GateChanges` | src/Cinder.Web/DashServer.cs |
| web_api.py | `Dash.server_tab()` | `Dash.ServerTab` | src/Cinder.Web/DashServer.cs |
| web_api.py | `Dash.server_ping()` | `Dash.ServerPing` | src/Cinder.Web/DashServer.cs |
| web_api.py | `Dash.server_setup()` | `Dash.ServerSetup` | src/Cinder.Web/DashServer.cs |
| web_api.py | `Dash.server_undo()` | `Dash.ServerUndo` | src/Cinder.Web/DashServer.cs |
| web_api.py | `start_web()` | `Dash.StartWeb` | src/Cinder.Web/Dash.cs |
| web_favs.py | `FAV_ID` | `Favs.FavId` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FAV_TYPES` | `Favs.FavTypes` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `PER_PAGE` | `Favs.PerPage` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `THUMB` | `Favs.ThumbSet` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `SHOW_KEY` | `Favs.ShowKey` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `SOURCES` | `Favs.Sources` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `fail()` | `Favs.Fail` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `open_image()` | `Favs.OpenImage` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `jpeg()` | `Favs.Jpeg` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `thumb()` | `Favs.Thumb` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `clean_copy()` | `Favs.CleanCopy` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `class Favorites` | `Favorites` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.__init__()` | `Favorites.ctor` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.load()` | `Favorites.Load` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.save()` | `Favorites.Save` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.find()` | `Favorites.Find` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.used()` | `Favorites.Used` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.add()` | `Favorites.Add` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.remove()` | `Favorites.Remove` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.note()` | `Favorites.Note` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.read()` | `Favorites.Read` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.thumb()` | `Favorites.Thumb` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `Favorites.page()` | `Favorites.Page` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `class FavRoutes` | `Dash (partial, DashFavs.cs)` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.fav_setup()` | `Dash.FavSetup` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.fav_row()` | `Dash.FavRow` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.favs_tab()` | `Dash.FavsTab` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.picture()` | `Dash.Picture` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.fav_file()` | `Dash.FavFile` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.fav_thumb()` | `Dash.FavThumb` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.gallery_thumb()` | `Dash.GalleryThumb` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.fav_add()` | `Dash.FavAdd` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.fav_remove()` | `Dash.FavRemove` | src/Cinder.Web/DashFavs.cs |
| web_favs.py | `FavRoutes.fav_note()` | `Dash.FavNote` | src/Cinder.Web/DashFavs.cs |
| web_live.py | `asset_url()` | `DiscordLive.AssetUrl` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `class DiscordLive` | `DiscordLive` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.__init__()` | `DiscordLive.ctor` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.guild()` | `DiscordLive.Guild` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.text_channels()` | `DiscordLive.TextChannels` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.voice_channels()` | `DiscordLive.VoiceChannels` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.voice_people()` | `DiscordLive.VoicePeople` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.members()` | `DiscordLive.Members` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.member_name()` | `DiscordLive.MemberName` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.typing()` | `DiscordLive.Typing` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.cached()` | `DiscordLive.Cached` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.forget()` | `DiscordLive.Forget` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.profile()` | `DiscordLive.Profile` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.guild_info()` | `DiscordLive.GuildInfo` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.ping_now()` | `DiscordLive.PingNow` | src/Cinder.Discord/DiscordLive.cs |
| web_live.py | `DiscordLive.run_setup()` | `DiscordLive.RunSetup` | src/Cinder.Discord/DiscordLive.cs |
| web_refs.py | `REF_NAME` | `Dash.RefName` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `REF_KINDS` | `Dash.RefKinds` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `UPLOAD_LIMIT` | `Dash.UploadLimit` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `SELFIE` | `Dash.Selfie` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `fail()` | `Dash.Fail` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `class RefRoutes` | `Dash (partial, DashRefs.cs)` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.ref_dir()` | `Dash.RefDir` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.call_refs()` | `Dash.CallRefs` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.ref_name()` | `Dash.RefName` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.ref_state()` | `Dash.RefState` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.refs_tab()` | `Dash.RefsTab` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.ref_file()` | `Dash.RefFile` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.ref_upload()` | `Dash.RefUpload` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.ref_delete()` | `Dash.RefDelete` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.ref_settings()` | `Dash.RefSettings` | src/Cinder.Web/DashRefs.cs |
| web_refs.py | `RefRoutes.ref_test()` | `Dash.RefTest` | src/Cinder.Web/DashRefs.cs |
| web_train.py | `LIBS` | `Dash.Libs` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `IMPORTS` | `Dash.Imports` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `SPLIT` | `Dash.Split` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `OUTCOMES` | `Dash.Outcomes` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `class Job` | `TrainJob` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `Job.__init__()` | `TrainJob.ctor` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `Job.running()` | `TrainJob.Running` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `Job.start()` | `TrainJob.Start` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `Job.add()` | `TrainJob.Add` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `Job.read()` | `TrainJob.Read` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `Job.wait()` | `TrainJob.Wait` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `Job.signal()` | `TrainJob.Signal` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `Job.stop()` | `TrainJob.Stop` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `Job.info()` | `TrainJob.Info` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `setting()` | `Dash.Setting` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `number()` | `Dash.Number` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `class TrainingRoutes` | `Dash (partial, DashTraining.cs)` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.training_setup()` | `Dash.TrainingSetup` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.adapters()` | `Dash.Adapters` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.train_settings()` | `Dash.TrainSettings` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.default_argv()` | `Dash.DefaultArgv` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.check_imports()` | `Dash.CheckImports` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.free_vram()` | `Dash.FreeVram` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.example_count()` | `Dash.ExampleCount` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.preflight()` | `Dash.Preflight` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.block_gpu()` | `Dash.BlockGpu` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.unblock_gpu()` | `Dash.UnblockGpu` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.unload_all()` | `Dash.UnloadAll` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.wait_vram()` | `Dash.WaitVram` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.after_job()` | `Dash.AfterJob` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.reload_llm()` | `Dash.ReloadLlm` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.adapter_list()` | `Dash.AdapterList` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.train_state()` | `Dash.TrainState` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.training_tab()` | `Dash.TrainingTab` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.training_unrate()` | `Dash.TrainingUnrate` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.busy_training()` | `Dash.BusyTraining` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.training_check()` | `Dash.TrainingCheck` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.training_start()` | `Dash.TrainingStart` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.training_cancel()` | `Dash.TrainingCancel` | src/Cinder.Web/DashTraining.cs |
| web_train.py | `TrainingRoutes.training_rollback()` | `Dash.TrainingRollback` | src/Cinder.Web/DashTraining.cs |
| web_ui.py | `HERE` | `WebUi.Here` | src/Cinder.Web/WebUi.cs |
| web_ui.py | `parts()` | `WebUi.Parts` | src/Cinder.Web/WebUi.cs |
| web_ui.py | `render()` | `WebUi.Render` | src/Cinder.Web/WebUi.cs |
| webtools.py | `TIMEOUT` | `WebTools.Timeout` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `PAGE_CAP` | `WebTools.PageCap` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `IMAGE_CAP` | `WebTools.ImageCap` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `PAGE_CHARS` | `WebTools.PageChars` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `MAX_HOPS` | `WebTools.MaxHops` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WEB_PER_MINUTE` | `WebTools.WebPerMinute` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `REDIRECTS` | `WebTools.Redirects` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `UNTRUSTED` | `WebTools.Untrusted` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `IMAGE_TYPES` | `WebTools.ImageTypes` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `PAGE_TYPES` | `WebTools.PageTypes` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `AGENT` | `WebTools.Agent` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `class WebError` | `WebError` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `public()` | `WebTools.Public` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `system_resolve()` | `WebTools.SystemResolve` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `check_url()` | `WebTools.CheckUrl` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `class GuardResolver` | `GuardResolver` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `GuardResolver.__init__()` | `GuardResolver.ctor` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `GuardResolver.resolve()` | `GuardResolver.Resolve` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `GuardResolver.close()` | `GuardResolver.Close` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `class Page` | `Page` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `Page.__init__()` | `Page.ctor` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `Page.text()` | `Page.Text` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `class Fetcher` | `Fetcher` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `Fetcher.__init__()` | `Fetcher.ctor` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `Fetcher.open_session()` | `Fetcher.OpenSession` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `Fetcher.close()` | `Fetcher.Close` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `Fetcher.get()` | `Fetcher.Get` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `Fetcher.walk()` | `Fetcher.Walk` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `sniff()` | `WebTools.Sniff` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `get_image()` | `WebTools.GetImage` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `class Text` | `HtmlText` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `Text.__init__()` | `HtmlText.ctor` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `Text.handle_starttag()` | `HtmlText.HandleStarttag` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `Text.handle_endtag()` | `HtmlText.HandleEndtag` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `Text.handle_data()` | `HtmlText.HandleData` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `html_text()` | `WebTools.HtmlText` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `class DdgsSearch` | `DdgsSearch` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `DdgsSearch.text()` | `DdgsSearch.Text` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `DdgsSearch.images()` | `DdgsSearch.Images` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `is_url()` | `WebTools.IsUrl` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `switch_on()` | `WebTools.SwitchOn` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `switch_command()` | `WebTools.SwitchCommand` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `web_command()` | `WebTools.WebCommand` | src/Cinder.Core/Tools/GuardsText.cs |
| webtools.py | `class WebTools` | `WebTools` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WebTools.__init__()` | `WebTools.ctor` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WebTools.handlers()` | `WebTools.Handlers` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WebTools.now()` | `WebTools.Now` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WebTools.gate()` | `WebTools.Gate` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WebTools.web_search()` | `WebTools.WebSearch` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WebTools.fetch_page()` | `WebTools.FetchPage` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WebTools.find_images()` | `WebTools.FindImages` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WebTools.image_search()` | `WebTools.ImageSearch` | src/Cinder.Core/Tools/WebTools.cs |
| webtools.py | `WebTools.post_web_image()` | `WebTools.PostWebImage` | src/Cinder.Core/Tools/WebTools.cs |
