# Cinder

Cinder is a Discord bot with a personality: a gray-haired cat girl who hangs out in a small friends server, chats, reacts, draws pictures, joins voice, and uses her own Linux desktop (browser, games, paint). This repo is the C# bot. It started as a line-by-line port of the Python bot in `cinder-ui` and replaced it in production; the Python repo still holds the dashboard UI files, the persona, the training pipeline and the GPU side services.

## How the cinderai repos fit together

Cinder is one bot split over three repos. Think of it as a brain, her face and toolbox, and a pair of hands in the browser.

```
                 Discord (chat + voice)
                          |
                          v
   +------------------------------------------------+
   |  cinder  (C#)  = the brain, the running bot     |
   |  Discord bot, voice, memory, tools, dashboard   |
   |  web server, bridge server                      |
   +------------------------------------------------+
        |  reads files from ../cinder-ui   |  bridge websocket
        |  (ui/, persona.md, look files,   |  ws://127.0.0.1:8000
        |   desktop_apps.json)             |
        v                                  v
   +-------------------------+     +---------------------------+
   |  cinder-ui  (Python)    |     |  cinder-browser  (JS)     |
   |  dashboard pages, her   |     |  Brave extension: she     |
   |  persona and looks, GPU |     |  reads and clicks web     |
   |  services, training     |     |  pages through it         |
   +-------------------------+     +---------------------------+
        |  HTTP on 127.0.0.1
        v
   image :7870   whisper :7871   tts :7872   (+ Ollama :11434)
```

| repo | what it is | who talks to it | change it when you want to... |
|---|---|---|---|
| **cinder** | The C# bot that actually runs: Discord chat and voice, her memory, all her tools, the dashboard API (`/cinder`), the Discord Activity and the public site, and the bridge server for games and the browser extension. | Discord, your browser (dashboard), the extension (bridge on port 8000), the GPU services over HTTP. | change how she thinks, talks, remembers, uses tools, joins voice, or what the dashboard API does. |
| **cinder-ui** | The Python side: the dashboard web pages (`ui/`), her persona and look text, the image / Whisper / TTS services, and the training pipeline. Also the original Python bot the C# one was ported from (kept as the reference for parity tests). | The C# bot reads its files at startup (`CINDER_UI`, `CINDER_ROOT`); the services are called by the bot over HTTP. | change a dashboard page, her personality text, the picture / voice services, or training. |
| **cinder-browser** | A small Brave/Chromium extension. It connects to the bot's bridge and gives her a list of what is on the page plus safe actions (click, type, scroll, go to). | Connects to the bot's bridge (`ws://127.0.0.1:8000`). Nothing talks to it except the bot. | change what she can do in the browser or the browser safety rules. |
| **cinder-installer** | The guided installer (C + goome, window or text wizard). Sets up the bot, cinder-ui, the services, the extension and the dashboard login on a Linux box, from the channel you pick. | You run it. It downloads releases or branch tarballs of the other three. | change how Cinder gets installed or configured. |

Running them together, on one machine:

1. Put the repos side by side: `cinderai/cinder`, `cinderai/cinder-ui`, `cinderai/cinder-browser`. The C# repo looks for `../cinder-ui` (or set `CINDER_UI` and `CINDER_ROOT`).
2. Start Ollama, then the GPU services from `cinder-ui/services` (`services/install.sh` sets them up as systemd units).
3. Build and start the bot from `cinder` (`scripts/build.sh`, then run `publish/cinder` with a filled-in `cinder.env`). It serves the dashboard and opens the bridge.
4. Load `cinder-browser` as an unpacked extension in Brave on her desktop and point it at `ws://127.0.0.1:8000`.

The full picture is in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Branches and release channels

| Channel | Branch | Release | What it means |
|---|---|---|---|
| Stable | `main` | `main-<sha>`, the "latest" release | the one to run. Only gets what already sat on beta |
| Beta | `beta` | `beta-<sha>`, prerelease | testing. Should work, can have rough edges |
| Dev | `dev` | `dev-<sha>`, prerelease | newest stuff, may break |

Changes go feature branch -> PR into `dev` -> PR `dev` into `beta` -> PR `beta` into `main`. A push to any of the three runs CI and, once it is green, publishes `cinder-linux-x64.tar.gz` and its `.sha256` for that channel. Only the newest 3 beta and 3 dev prereleases are kept. The gated auto-update in `deploy/auto-update` follows one channel too (`CHANNEL=stable|beta|dev`, stable by default).

The channels line up across the repos: `cinder`, `cinder-ui`, `cinder-browser` and `cinder-installer` all have the same three branches, so a dev bot goes with dev cinder-ui and the dev extension. The installer uses stable unless you pick beta or dev, for everything or per part.

## Architecture

```
Discord gateway / voice (Discord.Net + DAVE)          browser (dashboard, Activity, site)
            |                                                    |
      Cinder.Discord  -------------------------------->  Cinder.Web (Kestrel, /cinder, /activity, site host)
            |                                                    |
            +------------------->  Cinder.Core  <----------------+
                                   |  Brain: gating, decider, agent tool loop, persona + context
                                   |  Memory: SQLite log, FTS search, notes, reflection
                                   |  Tools: ~40 typed tools (chat, images, web, desktop, games)
                                   |  Voice: VAD turns, Whisper STT, TTS, barge-in
                                   |  Safety / Filter: output filter, minor/real-person guards
                                   |  Steam, Launchers, Fast: her games and the fast game loop
                                   |  Train: export, gate and schedule for the weekly LoRA
                                   |  Bridge: Neuro-SDK style websocket for games / the browser extension
            |
   local services over HTTP: Ollama (LLM), image server, Whisper, TTS (see cinder-ui/services)
```

| folder | what |
|---|---|
| `src/Cinder.Core` | all bot logic, no Discord types; `Py/` holds exact ports of the Python helpers the logic depends on (random, regex, json, string formatting) |
| `src/Cinder.Discord` | Discord client, voice link, rich presence |
| `src/Cinder.Web` | dashboard API, Discord Activity, public site, bridge server |
| `src/Cinder.Host` | `cinder` executable: runs the bot, plus subcommands `train`, `avatar`, `activity-dev`, `set-bio-link`, `rpc-serve` |
| `tests/Cinder.Tests` | xUnit suite (ported pytest suite plus C# only tests) |
| `tests/Cinder.Fakes` | virtual clock / loop and fakes shared by tests and the parity runner |
| `parity/` | scripted scenarios, recorded Python goldens and helper vectors, see PARITY.md |
| `tools/` | parity runner, probes, benchmarks, filter evaluation |
| `libs/` | patched Discord.Net 3.20.1 builds with DAVE voice encryption (third party, see PORTING.md) |
| `data/` | filter presets and game profiles shipped with the bot |
| `ui/site` | public landing page; the dashboard UI files come from `cinder-ui/ui` |
| `scripts/` | build, test, desktop and GPU setup scripts, systemd units for her desktop |
| `docs/` | feature notes, `DEPLOY-NOTES.md` for how a deployment looks |

## Build and test

Needs the .NET 10 SDK. Clone `cinder-ui` next to this repo (the tests and `scripts/build.sh` read its `ui/`, `desktop_apps.json` and avatar fixtures from `../cinder-ui`, or set `CINDER_UI` / `CINDER_PY`).

```
dotnet build
dotnet build tests/Cinder.Tests -v q
dotnet test tests/Cinder.Tests --no-build
```

A handful of tests depend on timing (desktop, voice, mood reroll) and can fail on a loaded machine; rerun them alone with `--filter`.

Parity against the Python bot: `scripts/parity.sh check` (C# only, against the committed goldens) or `scripts/parity.sh` (records fresh goldens, needs the Python repo and its venv).

## Run

```
scripts/build.sh              # self-contained linux-x64 build in publish/, copies the UI and persona from ../cinder-ui
cp cinder.env.example publish/cinder.env
# fill in DISCORD_TOKEN and ALLOWED_GUILD_ID at least
CINDER_ROOT=$PWD/publish publish/cinder
```

The bot also needs `libdave.so` and `libopus.so` next to the binary for voice, and an Ollama server with the models named in the env file (or a hosted API, see `docs/providers.md`). See `docs/DEPLOY-NOTES.md` for the full picture (service user, GPU desktop, image service, training).

## Configuration

Everything is set through environment variables, read from `cinder.env` in `CINDER_ROOT` and from the process environment. `cinder.env.example` lists every variable the code reads; empty means the built-in default. The ones that matter first:

- `DISCORD_TOKEN`, `ALLOWED_GUILD_ID`, `OWNER_ID`: the bot account, the one guild she answers in, and the owner's Discord user id
- `OLLAMA_URL`, `LOCAL_MODEL`, `VISION_MODEL`, `DEEPSEEK_API_KEY`: the models
- `LLM_PROVIDER`, `LLM_BASE_URL`, `LLM_API_KEY`, `LLM_MODEL` (and the same for `VISION_*`, `FILTER_*`, `HELPER_*`): run chat, vision, the filter or the hard questions helper on a hosted API instead of Ollama, see [docs/providers.md](docs/providers.md)
- `IMAGE_URL`, `WHISPER_URL`, `TTS_URL`: the GPU side services
- `WHISPER_PROVIDER`, `TTS_PROVIDER`, `IMAGE_PROVIDER` (with `*_BASE_URL`, `*_API_KEY`, `*_MODEL`): use a hosted API (OpenAI, Groq, Together, ElevenLabs or any OpenAI-compatible server) instead of the local service for speech to text, her voice or pictures. Empty keeps the local services. What each provider supports and what is lost is in [docs/providers.md](docs/providers.md)
- `WEB_KEY`, `WEB_PORT`, `WEB_BIND`, `BASE_PATH`: the dashboard; it only starts when `WEB_KEY` is set and must sit behind an authenticating reverse proxy
- `SITE_HOST`, `DISCORD_CLIENT_ID`, `DISCORD_CLIENT_SECRET`: public site and Discord Activity login

Never commit `cinder.env` or anything under `data/`.

## Notes

- Example values use placeholders: `example.com` / `example.net` hosts, `198.51.100.x` and `192.168.10.x` addresses, `ned` as the owner's name and login, `cinder-host` as the machine she runs on. Replace them for a real deployment.
- Snowflake ids in tests are fake.

## License

Private, all rights reserved for now. The files in `libs/` are builds of Discord.Net (MIT) with patches, under their own license.
