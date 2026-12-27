<h1 align="center">🐈 Cinder 🐈</h1>
<p align="center"><b>A gray-haired cat girl who lives in a Discord server</b></p>
<p align="center">
<a href="https://sevvy-wevvy.com/discord"><img src="https://img.shields.io/discord/1398944180079689728?label=Discord&style=for-the-badge" alt="Discord"></a>
</p>
<p align="center">
I made her for a small friends server. She chats, reacts, draws pictures and joins voice, and she has her own Linux desktop for browsing, games and paint.
<br><br>
This repo is the C# bot. It started as a line by line port of the Python one in <code>cinder-ui</code> and has replaced it since.
</p>

<details>
<summary align="center"><b>🧩 How The Repos Fit Together 🧩</b></summary>
<br>

She's one bot split over a few repos. This one is the brain, `cinder-ui` is her dashboard, looks and GPU services, and `cinder-browser` lets her use web pages.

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
| **cinder** | The bot itself: Discord chat and voice, her memory, her tools, the dashboard API (`/cinder`), the Discord Activity, the public site and the bridge server for games and the browser extension. | Discord, your browser (dashboard), the extension (bridge on port 8000), the GPU services over HTTP. | change how she thinks, talks, remembers, uses tools, joins voice, or what the dashboard API does. |
| **cinder-ui** | The Python side: the dashboard web pages (`ui/`), her persona and look text, the image / Whisper / TTS services, and the training pipeline. The original Python bot is in there too, the parity tests compare against it. | The C# bot reads its files at startup (`CINDER_UI`, `CINDER_ROOT`); the services are called by the bot over HTTP. | change a dashboard page, her personality text, the picture / voice services, or training. |
| **cinder-browser** | A small Brave/Chromium extension. It tells her what's on the page and lets her click, type, scroll and go places. | Connects to the bot's bridge (`ws://127.0.0.1:8000`). Only the bot talks to it. | change what she can do in the browser or the browser safety rules. |
| **cinder-installer** | The guided installer (C + goome, window or text wizard). Sets up the bot, cinder-ui, the services, the extension and the dashboard login on a Linux box, from the channel you pick. | You run it. It downloads releases or branch tarballs of the other three. | change how Cinder gets installed or configured. |

To run it all on one machine:

1. Put the repos side by side: `cinderai/cinder`, `cinderai/cinder-ui`, `cinderai/cinder-browser`. The C# repo looks for `../cinder-ui` (or set `CINDER_UI` and `CINDER_ROOT`).
2. Start Ollama, then the GPU services from `cinder-ui/services` (`services/install.sh` sets up the picture and speech ones as systemd units, `cinder-tts.service` is the voice).
3. Build and start the bot from `cinder` (`scripts/build.sh`, then run `publish/cinder` with a filled-in `cinder.env`). It serves the dashboard and opens the bridge.
4. Load `cinder-browser` as an unpacked extension in Brave on her desktop and point it at `ws://127.0.0.1:8000`.

[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) goes deeper.

</details>

<details>
<summary align="center"><b>▶️ Run Her ▶️</b></summary>
<br>

```
git clone https://github.com/cinderai/cinder
git clone https://github.com/cinderai/cinder-ui
cd cinder
scripts/build.sh              # self-contained linux-x64 build in publish/, copies the UI and persona from ../cinder-ui
cp cinder.env.example publish/cinder.env
# fill in the first block of publish/cinder.env
publish/cinder config check
publish/cinder
```

The bot also needs `libdave.so` and `libopus.so` next to the binary for voice, and an Ollama server with the models named in the env file (or a hosted API, see `docs/providers.md`). `docs/DEPLOY-NOTES.md` has the rest: service user, GPU desktop, image service, training.

### In a container

This works with Docker or rootless Podman and you don't need .NET:

```
sh container/run.sh
```

The first run makes `container/cinder.env`. Fill in the token and ids, then run it again. Compose files, GPU setup and a systemd unit for Podman are in [docs/CONTAINERS.md](docs/CONTAINERS.md).

</details>

<details>
<summary align="center"><b>⚙️ Settings ⚙️</b></summary>
<br>

There's two files. `cinder.env` has the token, keys and addresses: fill in the first block (bot token, server id, your own id, and Ollama if it isn't on the same machine) and leave the rest. `cinder.toml` is optional and says how she behaves.

```
cinder config check    # lists every mistake at once and shows which features are on
cinder config init     # writes a cinder.toml with everything explained
cinder config show     # every setting, its value and where it came from
```

- [docs/CUSTOMIZE.md](docs/CUSTOMIZE.md): give her another name or personality, keep her in a few channels, make her quiet, turn off risky tools, run on a small computer
- [docs/CONFIG.md](docs/CONFIG.md): the walkthrough, three example setups and a table with every setting
- [docs/providers.md](docs/providers.md): hosted models and voices

Never commit `cinder.env` or anything under `data/`.

</details>

<details>
<summary align="center"><b>🛠 Build And Test 🛠</b></summary>
<br>

Needs the .NET 10 SDK. Clone `cinder-ui` next to this repo (the tests and `scripts/build.sh` read its `ui/`, `desktop_apps.json` and avatar fixtures from `../cinder-ui`, or set `CINDER_UI` / `CINDER_PY`).

```
dotnet build
dotnet build tests/Cinder.Tests -v q
dotnet test tests/Cinder.Tests --no-build
```

A few tests depend on timing (desktop, voice, mood reroll) and can fail when the pc is busy. Run those again alone with `--filter`.

To compare her with the Python bot run `scripts/parity.sh check`, it only runs the C# side against the committed goldens. Plain `scripts/parity.sh` records new goldens over the old ones and needs the Python repo and its venv. Not everything matches right now, PARITY.md says what.

</details>

<details>
<summary align="center"><b>🧠 What's In Here 🧠</b></summary>
<br>

```
Discord gateway / voice (Discord.Net + DAVE)          browser (dashboard, Activity, site)
            |                                                    |
      Cinder.Discord  -------------------------------->  Cinder.Web (Kestrel, /cinder, /activity, site host)
            |                                                    |
            +------------------->  Cinder.Core  <----------------+
                                   |  Brain: gating, decider, agent tool loop, persona + context
                                   |  Memory: SQLite log, FTS search, notes, reflection
                                   |  Tools: about 80 typed tools (chat, images, web, desktop, games)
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
| `src/Cinder.Host` | `cinder` executable: runs the bot, plus subcommands `config check`, `config show`, `config init`, `train`, `avatar`, `activity-dev`, `set-bio-link`, `rpc-serve` |
| `tests/Cinder.Tests` | xUnit suite (ported pytest suite plus C# only tests) |
| `tests/Cinder.Fakes` | virtual clock / loop and fakes shared by tests and the parity runner |
| `parity/` | scripted scenarios, recorded Python goldens and helper vectors, see PARITY.md |
| `tools/` | parity runner, probes, benchmarks, filter evaluation |
| `libs/` | Discord.Net 3.20.1 builds with a fix for DAVE voice encryption (third party, see [libs/PATCHES.md](libs/PATCHES.md)) |
| `data/` | filter presets and game profiles shipped with the bot |
| `ui/site` | public landing page; the dashboard UI files come from `cinder-ui/ui` |
| `scripts/` | build, test, desktop and GPU setup scripts, systemd units for her desktop |
| `docs/` | feature notes, `DEPLOY-NOTES.md` for how a deployment looks |

</details>

<details>
<summary align="center"><b>🌿 Branches And Releases 🌿</b></summary>
<br>

| Channel | Branch | Release | What it means |
|---|---|---|---|
| Stable | `main` | `main-<sha>`, the "latest" release | the one to run, only gets what already sat on beta |
| Beta | `beta` | `beta-<sha>`, prerelease | testing. Should work, can have rough edges |
| Dev | `dev` | `dev-<sha>`, prerelease | newest stuff, may break |

Changes go feature branch -> PR into `dev` -> PR `dev` into `beta` -> PR `beta` into `main`. A push to any of the three runs CI and, once it is green, publishes `cinder-linux-x64.tar.gz` and its `.sha256` for that channel. Only the newest 3 beta and 3 dev prereleases are kept. The gated auto-update in `deploy/auto-update` follows one channel too (`CHANNEL=stable|beta|dev`, stable by default).

Every repo has the same three branches (`cinder`, `cinder-ui`, `cinder-browser` and `cinder-installer`), so a dev bot goes with dev cinder-ui and the dev extension. The installer uses stable unless you pick beta or dev, for everything or per part.

</details>

<details>
<summary align="center"><b>📝 Notes 📝</b></summary>
<br>

- The example values are placeholders: `example.com` / `example.net` hosts, `198.51.100.x` and `192.168.10.x` addresses, `ned` as the owner's name and login, `cinder-host` as the machine she runs on. Swap them for your own.
- The Discord ids in the tests are fake.

</details>

<details>
<summary align="center"><b>⚖️ License ⚖️</b></summary>
<br>

GPL-3.0, see [LICENSE](LICENSE). Use it, change it, share it, just keep it open under the same license.

The Discord.Net files in `libs/` are MIT and not mine, [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) has the details. The models and voices she uses have their own licenses, those are in [docs/LICENSES.md](docs/LICENSES.md) with a note about her art.

</details>
