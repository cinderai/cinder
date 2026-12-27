# Setting Cinder up

All settings live in one file called `cinder.env`. Copy `cinder.env.example` to it, fill in the first block and she can start. The bot and the Python side (`cinder-ui`) read the same file, and both repos ship the same example.

## The part you have to fill in

```
DISCORD_TOKEN=
ALLOWED_GUILD_ID=
OWNER_ID=
OLLAMA_URL=http://127.0.0.1:11434
LOCAL_MODEL=qwen3:8b
```

1. Make an app at [discord.com/developers/applications](https://discord.com/developers/applications). Under Bot, press Reset Token and copy the result to `DISCORD_TOKEN`. Turn on the Message Content and Server Members intents on the same page.
2. In Discord, turn on Developer Mode (Settings, Advanced). Right click your server and copy its id to `ALLOWED_GUILD_ID`, then right click your own name and copy that id to `OWNER_ID`. If you leave `OWNER_ID` empty, whoever made the Discord app is her owner.
3. Install [Ollama](https://ollama.com) and run `ollama pull qwen3:8b`. The last two lines can stay as they are.

Then test the file:

```
./cinder config check
```

It lists everything that's wrong in one go, says what to do about it, and shows which features are on or off and why. It never prints tokens or keys. If the file is somewhere else, use `./cinder config check --env /path/to/cinder.env`. On the Python side the same check is `python config.py --check`, which also looks at the voice, picture and training files. On a machine that only runs the services, add `--services`.

She runs the same check when she starts. Lines marked `fix` stop her with exit code 78. Lines marked `note` don't: she uses the default for that setting and carries on.

The check can't tell if Discord really accepts the token. If Discord turns her away when she logs in, she prints why and stops, also with exit code 78. Either the token is wrong (press Reset Token and copy the new one), or Server Members Intent and Message Content Intent are off on the Bot page.

## How the file works

- A line that starts with `#` is off and shows the default. Remove the `#` to change it.
- An empty value means the default. Two are different: `VISION_MODEL=` turns vision off and `BASE_PATH=` puts the dashboard at `/`.
- Switches take `on` or `off`. `1`, `0`, `true`, `false`, `yes` and `no` work too.
- Comments need their own line. In `WEB_PORT=8088 # dashboard` the comment becomes part of the value.
- She looks for `cinder.env` in `CINDER_ROOT`, or next to the binary if that isn't set. Real environment variables, for example from a systemd unit, win over the file.

## Features

| feature | on by default | settings | needs |
|---|---|---|---|
| chat | yes | `OLLAMA_URL`, `LOCAL_MODEL`, or `LLM_*` for a hosted model | Ollama or an API key |
| vision | yes | `VISION_MODEL`, or `VISION_*` | `ollama pull qwen2.5vl:3b` |
| help with hard questions | no | `HELPER_*` | an API key |
| hearing | yes | `WHISPER_*` | the whisper service, or an API key |
| speaking | yes | `TTS_*`, `PIPER_DIR` | the tts service, or an API key |
| pictures | yes | `IMAGE_*`, `LOOK_*` | the image service on an NVIDIA GPU, or an API key |
| desktop and games | yes, but off in the example file | `CINDER_DESKTOP`, `DESKTOP_*`, `SCREEN_*` | an X display and the setup scripts in `scripts/` |
| avatar | yes | `CINDER_AVATAR`, `AVATAR_DIR` | the dashboard |
| browser and game bridge | yes | `CINDER_BRIDGE`, `CINDER_BRIDGE_*` | the `cinder-browser` extension or a game |
| dashboard | no | `WEB_KEY`, `WEB_*`, `BASE_PATH` | a reverse proxy with a login |
| public site and Activity | no | `SITE_HOST`, `DISCORD_CLIENT_ID`, `DISCORD_CLIENT_SECRET` | the dashboard and a domain |
| AI output filter | no | `FILTER_MODEL`, `FILTER_*` | a small extra model, the word lists work without it |
| training | no | `TRAIN_*` | an NVIDIA GPU, a local chat model and a base model |

Hearing, speaking and pictures being on only means she'll try. If the service isn't running she says she can't do it, and chat keeps working.

## Small box without a GPU

Chat runs on the processor, so replies take a while. A smaller model and more patience help. Speech works on a CPU too. Pictures need an NVIDIA GPU or an API, so leave the image service out.

```
DISCORD_TOKEN=your-bot-token
ALLOWED_GUILD_ID=100000000000000001
OWNER_ID=100000000000000002
OLLAMA_URL=http://127.0.0.1:11434
LOCAL_MODEL=qwen3:1.7b
VISION_MODEL=
LLM_TIMEOUT=300
DECIDE_TIMEOUT=90
CONTEXT_TOKENS=4096
WHISPER_DEVICE=cpu
WHISPER_MODEL=base
CINDER_DESKTOP=off
CINDER_BRIDGE=off
```

`WHISPER_DEVICE` defaults to `auto`, which picks the CPU by itself when there's no GPU. Setting it only saves the guess.

## One machine with a GPU

The defaults are made for this, with about 16 GB of GPU memory. Everything runs next to the bot, so there are no addresses to change.

```
DISCORD_TOKEN=your-bot-token
ALLOWED_GUILD_ID=100000000000000001
OWNER_ID=100000000000000002
OLLAMA_URL=http://127.0.0.1:11434
LOCAL_MODEL=qwen3:8b
IMAGE_CHECKPOINT=/srv/cinder/checkpoints/animagine-xl-4.0.safetensors
CINDER_DESKTOP=on
WEB_KEY=a-long-random-string
WEB_OWNER_USER=your-login-name
```

Leave `CINDER_DESKTOP=off` until her desktop is set up, see [DEPLOY-NOTES.md](DEPLOY-NOTES.md).

## Bot on one server, models on another

The bot itself is light. Put it on any small server and point it at the machine with the GPU. Run Ollama and the services from `cinder-ui/services` there, listening on an address the bot can reach.

```
DISCORD_TOKEN=your-bot-token
ALLOWED_GUILD_ID=100000000000000001
OWNER_ID=100000000000000002
OLLAMA_URL=http://gpu-box:11434
LOCAL_MODEL=qwen3:8b
WHISPER_URL=http://gpu-box:7871
TTS_URL=http://gpu-box:7872
IMAGE_URL=http://gpu-box:7870
CINDER_DESKTOP=off
```

`WHISPER_DEVICE`, `WHISPER_MODEL`, `IMAGE_CHECKPOINT`, `PIPER_DIR` and `TTS_VOICE` belong in the `cinder.env` on the GPU machine, because the services read them. Neither Ollama nor the services ask for a password, so only let the bot's address through the firewall.

Any of these can be an API instead, see [providers.md](providers.md).

## Keys that mean two things

- `WHISPER_MODEL` is a model size like `small` for the local service, and the API's model name when `WHISPER_PROVIDER` is set.
- `TTS_VOICE` is a Piper voice for the local service, and the API's voice when `TTS_PROVIDER` is set.

So don't run the local service from a file that's set up for the hosted one.

## Keys an installer writes

These cover every setup above. Anything else can be left out.

- always: `DISCORD_TOKEN`, `ALLOWED_GUILD_ID`, `OWNER_ID`, `OLLAMA_URL`, `LOCAL_MODEL`, `VISION_MODEL`
- where things are: `CINDER_ROOT`, `CINDER_UI`, `HF_HOME`
- switches: `CINDER_DESKTOP`, `CINDER_AVATAR`, `CINDER_BRIDGE`. Write `CINDER_DESKTOP=off` on a server without a screen, leaving it out means on
- slow machines: `LLM_TIMEOUT`, `DECIDE_TIMEOUT`, `CONTEXT_TOKENS`, `KEEP_WARM`
- hosted chat: `LLM_PROVIDER`, `LLM_BASE_URL`, `LLM_API_KEY`, `LLM_MODEL`, the same with `HELPER_`, and `VISION_PROVIDER`, `VISION_BASE_URL`, `VISION_API_KEY`
- speech to text: `WHISPER_URL`, `WHISPER_DEVICE`, `WHISPER_COMPUTE`, `WHISPER_MODEL`, `WHISPER_HOTWORDS`, `WHISPER_PROVIDER`, `WHISPER_BASE_URL`, `WHISPER_API_KEY`
- voice: `TTS_URL`, `PIPER_DIR`, `TTS_VOICE`, `TTS_PROVIDER`, `TTS_BASE_URL`, `TTS_API_KEY`, `TTS_MODEL`
- pictures: `IMAGE_URL`, `IMAGE_CHECKPOINT`, `IMAGE_PROVIDER`, `IMAGE_BASE_URL`, `IMAGE_API_KEY`, `IMAGE_MODEL`
- desktop: `DESKTOP_DISPLAY`, `SCREEN_DISPLAY`, `DESKTOP_XAUTH`
- bridge: `CINDER_BRIDGE_BIND`, `CINDER_BRIDGE_PORT`, `CINDER_BRIDGE_TOKEN`
- dashboard: `WEB_KEY`, `WEB_PORT`, `WEB_BIND`, `BASE_PATH`, `WEB_OWNER_USER`
- public site: `SITE_HOST`, `DISCORD_CLIENT_ID`, `DISCORD_CLIENT_SECRET`, `DISCORD_REDIRECT_URI`

Once the files from `cinder-ui` are in `CINDER_ROOT`, run `./cinder config check --env <file>`. Before that it reports a missing `persona.md`. Exit code 0 means she can start, 78 means something needs fixing.
