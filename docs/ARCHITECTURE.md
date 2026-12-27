# Cinder architecture

Placeholders: `cinder-host` is the machine she runs on, `ned` the owner's login, `example.com` the public domain.

## The repos

| repo | language | role |
|---|---|---|
| `cinder` (this one) | C# / .NET 10 | the running bot: Discord, voice, memory, tools, web server, bridge |
| `cinder-ui` | Python + plain HTML/JS | dashboard pages, persona and look text, GPU services, training, and the original Python bot the parity tests compare against |
| `cinder-browser` | JavaScript (MV3 extension) | her hands in Brave: page snapshots and safe actions over the bridge |
| `cinder-installer` | C + goome | walks you through putting the other three on a Linux box, from whichever channel you pick |

```
                         Discord (chat + voice)
                                  |
                                  v
  +---------------------------------------------------------------+
  |  cinder  (one process: publish/cinder, systemd cinder-cs)     |
  |                                                               |
  |   Cinder.Discord  -->  Cinder.Core  <--  Cinder.Web           |
  |   gateway, voice       brain, memory,     dashboard /cinder,  |
  |                        tools, safety      Activity, site,     |
  |                                           bridge :8000        |
  +---------------------------------------------------------------+
     | files at startup         | HTTP 127.0.0.1         | websocket
     v                          v                        v
  cinder-ui checkout       Ollama :11434            cinder-browser
  (ui/, persona.md,        image  :7870             (in Brave on her
   look.txt, desktop_       whisper :7871            desktop)
   apps.json, services/)    tts    :7872
                            (services from cinder-ui)
```

## What happens when someone talks to her

1. `Cinder.Discord` gets the message. In voice it's Discord audio, then voice activity detection, then Whisper turns the speech into text.
2. `Brain/` decides if she answers. It checks the gate (right server, mentions and replies always get answered), and for anything else it asks the small decider model a cheap yes/no, with a cooldown per channel.
3. The context gets built from the persona (`persona.md` in cinder-ui), the recent chat, her notes about the people talking (`Memory/`, SQLite with full text search), her mood and the time.
4. Then the tool loop. The local model (Ollama) answers with tool calls: reply, react, remember, draw a picture, search the web, look at her desktop, join voice, play a game, use the browser and so on. Every tool checks its own arguments, switches and rate limits, and the results go back to the model for a few rounds at most.
5. On the way out the output filter blocks slurs, and AI-sounding tells and echoes get caught. Picture prompts have to get past the minor / real-person / sexual-content refusal before the image service ever sees them.
6. Text goes to Discord. In a call the reply goes to the TTS service and gets played back, and you can interrupt her.

In the background she also does memory reflection (tidying her notes), sends messages nobody asked for ("initiative"), watches screens and runs the weekly training check.

## Where things live in this repo

| folder | what |
|---|---|
| `src/Cinder.Core/Brain` | gating, decider, agent loop, context building |
| `src/Cinder.Core/Memory` | SQLite log, notes, reflection |
| `src/Cinder.Core/Tools` | the tools and their schemas, web tools, desktop tools, guards |
| `src/Cinder.Core/Voice` | voice turns, barge-in, TTS/STT clients |
| `src/Cinder.Core/Safety` | output filter, refusal lists |
| `src/Cinder.Core/Steam`, `Fast` | games: Steam, Roblox (Sober), Minecraft, the fast game loop |
| `src/Cinder.Core/Train` | training export, gate, schedule |
| `src/Cinder.Core/Bridge` | the Neuro-SDK style websocket that games and cinder-browser connect to |
| `src/Cinder.Core/Py` | exact C# ports of Python helpers (random, regex, json, formatting) so it behaves like the Python bot |
| `src/Cinder.Discord` | Discord client, voice link, rich presence |
| `src/Cinder.Web` | dashboard API, Discord Activity, public site, screen streaming, bridge server hosting |
| `src/Cinder.Host` | the `cinder` executable and its subcommands |
| `tests/` | xUnit tests (CI runs `scripts/ci-test.sh`) |
| `libs/` | Discord.Net builds with a voice fix, see `libs/PATCHES.md` |
| `parity/` | scenarios and recordings that prove C# and Python do the same thing (see PARITY.md) |
| `deploy/auto-update` | gated auto-update units for the bot host |

## Files and ports

| what | where | who uses it |
|---|---|---|
| settings | `cinder.env` in `CINDER_ROOT` (see `cinder.env.example`) | the bot |
| dashboard pages | `cinder-ui/ui` (`CINDER_UI`) | served by the bot under `/cinder` |
| persona, looks, desktop app list | `cinder-ui/persona.md`, `look.txt`, `appearance.md`, `desktop_apps.json` (`CINDER_ROOT`) | read by the bot |
| her database | `data/cinder.db` under `CINDER_ROOT` | the bot only, never in git |
| dashboard | `WEB_BIND:WEB_PORT` (default `127.0.0.1:8088`), behind an authenticating reverse proxy | your browser |
| bridge | `127.0.0.1:8000` (`CINDER_BRIDGE_*`) | cinder-browser, game integrations |
| models | Ollama `127.0.0.1:11434`, or a hosted API (`docs/providers.md`) | the bot |
| GPU services | image `:7870`, whisper `:7871`, tts `:7872` (from `cinder-ui/services`) | the bot |
| hosted APIs (optional) | speech, voice and pictures through OpenAI-compatible APIs or ElevenLabs instead of the GPU services, see [providers.md](providers.md) | the bot |

## Which repo do I change?

| I want to... | repo |
|---|---|
| change how she replies, a tool, memory, voice, games | `cinder` |
| change a dashboard page or button | `cinder-ui` (`ui/`), plus `cinder` if it needs a new API route |
| change her personality or how she looks | `cinder-ui` (`persona.md`, `look.txt`, `appearance.md`) |
| change picture / speech / voice services | `cinder-ui/services` |
| change training | `cinder-ui` (`train_*.py`) for the pipeline, `cinder` (`Train/`) for when and how the bot runs it |
| change what she can do in the browser | `cinder-browser` (and the bridge in `cinder` only if the protocol changes) |

## Running it

- For local development clone `cinder`, `cinder-ui` and `cinder-browser` side by side, run `dotnet build` in `cinder`, and test with `bash scripts/ci-test.sh`. The C# tests read `../cinder-ui`.
- For a real deployment (service user, GPU desktop, Ollama, services, training, push-to-deploy) see `docs/DEPLOY-NOTES.md`.
- Each repo has its own GitHub Actions workflow (`.github/workflows/ci.yml`) and its own CONTRIBUTING.md.

## Branches and release channels

All four repos have the same three branches. Work goes from a feature branch into `dev` with a PR, then `dev` into `beta`, then `beta` into `main`.

| channel | branch | releases (cinder, cinder-browser, cinder-installer) | what it means |
|---|---|---|---|
| stable | `main` (default) | `main-<sha>`, marked latest | the one to run, only gets what sat on beta |
| beta | `beta` | `beta-<sha>` prereleases, newest 3 kept | testing, should work |
| dev | `dev` | `dev-<sha>` prereleases, newest 3 kept | newest, may break |

cinder-ui has no release builds, the installer just downloads its branch for the channel. You pick one channel in the installer for everything, and can override single parts. `deploy/auto-update` follows one channel through `CHANNEL` in its env file.

Keep the parts on the same channel unless you know the versions fit together. A dev bot can expect dashboard files or bridge messages that only dev cinder-ui or dev cinder-browser have.
