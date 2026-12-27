# Setting Cinder up

There are two files. `cinder.env` holds the token, the keys and the addresses, and she needs it to start: copy `cinder.env.example` to it and fill in the first block. `cinder.toml` says how she behaves, like her name, her channels and what she can do. You can skip that one until you want to change something. [CUSTOMIZE.md](CUSTOMIZE.md) has examples to copy.

The bot and the Python side (`cinder-ui`) read the same files, and both repos ship the same examples.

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

## Two files, one set of settings

Make the second file with:

```
./cinder config init
```

That writes `cinder.toml` next to `cinder.env`, with everything switched off and explained. It never overwrites a file that's already there. Restart her after a change.

```
[her]
bot_name = "Luna"
owner_name = "Alex"

[where]
channels_only = [100000000000000005]
```

Every setting has one name. It's `BOT_NAME` in `cinder.env` and `bot_name` in `cinder.toml`, and any setting works in either file. The `[sections]` are only there to keep the file tidy. Tokens, keys and passwords have to stay in `cinder.env`, as does `CINDER_ROOT`.

If a setting is in more than one place, the later one wins:

1. the default
2. `cinder.toml`
3. `cinder.env`
4. a real environment variable, for example from systemd or Docker
5. a switch you changed on the dashboard or with a `/cinder` command, for the few settings that have one

The dashboard can't bring back what `TOOLS_OFF`, `TOOLS_ONLY`, `CINDER_SHELL` or `CINDER_MEMORY` took away.

To see what she ended up with and where each value came from:

```
./cinder config show
./cinder config show --changed
```

The second one leaves out everything that's still on its default. Keys and passwords show up as `[hidden]`, but the output does have your server id and addresses in it, so have a look before you paste it somewhere.

She's strict about `cinder.toml` and about the settings that limit her. A misspelled name or a channel id that isn't a number stops her with a `fix` line, so she never starts with fewer limits than you asked for.

`cinder.toml` is looked for next to `cinder.env`, then in `CINDER_ROOT`. Set `CINDER_CONFIG` to put it somewhere else. In the container that's `/cinder/cinder.toml`. The GPU services in `cinder-ui` look next to their `config.py`, so set `CINDER_CONFIG` in their `cinder.env` if yours is somewhere else.

## How cinder.env works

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
| shell commands | yes, but off in the example file | `CINDER_SHELL` | her own Linux user, see [DEPLOY-NOTES.md](DEPLOY-NOTES.md) |
| notes about people | yes | `CINDER_MEMORY`, `MEMORY_*` | nothing |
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
OLLAMA_NUM_CTX=4096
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

## Settings reference

Every setting there is, in the order of `cinder.env.example`. The names are for `cinder.env`, use lowercase in `cinder.toml`. A default of `on` or `off` is a switch.

### Required

| key | default | what it does |
|---|---|---|
| `DISCORD_TOKEN` | empty | Bot token. discord.com/developers/applications, your app, Bot, Reset Token |
| `ALLOWED_GUILD_ID` | empty | Id of the server she lives in. Turn on Developer Mode in Discord, right click the server, Copy Server ID |
| `OWNER_ID` | empty | Your own Discord user id, for the owner commands. Right click your name, Copy User ID. Empty means whoever made the Discord app |
| `OLLAMA_URL` | `http://127.0.0.1:11434` | Where Ollama runs. Use http://gpu-box:11434 if it's on another machine |
| `LOCAL_MODEL` | `qwen3:8b` | Chat model, get it with: ollama pull qwen3:8b |

### Chat and vision

| key | default | what it does |
|---|---|---|
| `VISION_MODEL` | `qwen2.5vl:3b` | Model that looks at pictures and screens. Leave it empty (VISION_MODEL=) to turn vision off |
| `LLM_TIMEOUT` | `90` | Seconds a whole reply may take. Try 300 when the model runs on a CPU |
| `DECIDE_TIMEOUT` | `30` | Seconds for the quick "should I answer this" check |
| `CONTEXT_TOKENS` | `8192` | Tokens of chat history and notes per reply. Lower it on small machines |
| `CONTEXT_MESSAGES` | `100` | Newest messages of a channel she looks at for a reply |
| `OLLAMA_NUM_CTX` | `8192` | Context size Ollama loads the chat model with, in tokens. Keep it at CONTEXT_TOKENS or higher. More needs more GPU memory |
| `CHAT_TEMPERATURE` | `0.9` | How random she is, 0 to 2. Lower is calmer |
| `CHAT_TOP_P` | `0.9` | Share of likely words she picks from, up to 1. Ollama only |
| `CHAT_REPEAT_PENALTY` | `1.15` | How hard repeated words are pushed down, 1 turns it off. Ollama only |
| `CHAT_KEEP_ALIVE` | empty | How long Ollama keeps the chat model loaded, like 30m or 2h, -1 is forever. Empty means 24h with KEEP_WARM and 30m without it |
| `TOOL_ROUNDS` | `6` | Most rounds of tools per reply. Fewer is faster on slow machines |
| `VRAM_BUDGET_MB` | `16000` | GPU memory in MB she shares between her models. Set it to the size of your card |
| `KEEP_WARM` | `on` | Keep the chat model loaded so the first reply is fast |
| `KEEP_WARM_POLL` | `15` | Seconds between checks that it's still loaded |

### Hosted chat models

| key | default | what it does |
|---|---|---|
| `LLM_PROVIDER` | `ollama` | Use an API instead of Ollama for chat: openai, anthropic, deepseek, openrouter, groq, together, mistral, gemini or custom. See docs/providers.md in cinder |
| `LLM_BASE_URL` | empty | API address. Only custom needs it, for example http://gpu-box:8000/v1 |
| `LLM_API_KEY` | empty | API key for LLM_PROVIDER |
| `LLM_MODEL` | empty | Model name at LLM_PROVIDER, for example gpt-4o-mini |
| `LLM_MAX_TOKENS` | `1024` | Longest hosted reply in tokens, only Anthropic uses it |
| `LLM_MIN_TOKENS` | `512` | Smallest token limit sent to hosted models, leaves thinking models room to finish |
| `VISION_PROVIDER` | `ollama` | Same as LLM_PROVIDER, for vision |
| `VISION_BASE_URL` | empty | API address for vision, only custom needs it |
| `VISION_API_KEY` | empty | API key for vision. Taken from LLM_API_KEY when both use the same provider |
| `HELPER_PROVIDER` | `deepseek` | Second opinion model for hard questions, same choices as LLM_PROVIDER |
| `HELPER_BASE_URL` | empty | API address for the helper, only custom needs it |
| `HELPER_API_KEY` | empty | API key for the helper. No key means no helper |
| `HELPER_MODEL` | `deepseek-chat` | Model name for the helper |
| `DEEPSEEK_API_KEY` | empty | Older way to set up the helper with DeepSeek, still works |
| `DEEPSEEK_BASE_URL` | `https://api.deepseek.com` | DeepSeek address for the older setup |
| `DEEPSEEK_MODEL` | `deepseek-chat` | DeepSeek model for the older setup |

### Who she is

| key | default | what it does |
|---|---|---|
| `BOT_NAME` | `Cinder` | Her name. Changes her prompt, what she answers to and how she writes about herself. The commands stay /cinder |
| `BOT_ALIASES` | empty | More names she answers to, and words speech to text mistakes her name for, separated by commas |
| `OWNER_NAME` | `ned` | What she calls you, the person who runs her |
| `BOT_TIMEZONE` | empty | Time zone she lives in, like Europe/Berlin. Empty means America/Chicago |
| `BOT_LANGUAGE` | empty | Language she writes in, like German. Empty leaves it to her |
| `PERSONA_FILE` | empty | Text file with her personality. Empty uses persona.md in CINDER_ROOT |
| `PROMPT_EXTRA` | empty | Something to add to her personality, like: You love trains and hate Mondays |
| `EXAMPLES_FILE` | empty | Text file with example lines that set her tone, one "them: ..." line and one "you: ..." line per example. Empty uses the built-in ones, an empty file uses none |
| `REPLY_LENGTH` | `normal` | How much she writes: short, normal or long |
| `MOODS` | `on` | Changing moods, running bits and small stories about her day. Turn it off for a steadier personality |
| `SWEARING` | `on` | Lets her swear. Off tells her not to and blocks it on the way out |
| `STATUS_TEXT` | empty | Fixed Discord status. Empty lets her pick her own |
| `STATUS_KIND` | `custom` | Kind of status for STATUS_TEXT: custom, playing, listening or watching |

### Where she talks

| key | default | what it does |
|---|---|---|
| `CHANNELS_ONLY` | empty | Channel ids she may use, the others don't exist for her. Ids are separated by commas, threads and categories count too |
| `CHANNELS_OFF` | empty | Channel ids that don't exist for her, she doesn't even read them |
| `CHANNELS_SILENT` | empty | Channel ids she reads and remembers but never writes in |
| `CHANNELS_MENTION` | empty | Channel ids where she only answers pings, replies and her name |
| `CHANNELS_CHAT` | empty | Channel ids where she only talks and reacts, without any other tool |
| `CHANNELS_DEFAULT` | `normal` | What she does in all other channels: normal, chat, mention, silent or off |
| `USERS_BLOCKED` | empty | User ids she ignores completely |
| `ADMIN_IDS` | empty | User ids that may use /cinder say, image, join, leave and pings, besides you |
| `DM_MODE` | `members` | Who can chat with her in DMs: members for everyone who hit Verify, owner for only you, or off |

### Voice

| key | default | what it does |
|---|---|---|
| `WHISPER_URL` | `http://127.0.0.1:7871` | Speech to text service from cinder-ui/services |
| `WHISPER_DEVICE` | `auto` | Where the local speech to text runs: auto, cuda or cpu. auto takes the GPU when there is one |
| `WHISPER_COMPUTE` | empty | Precision for local speech to text. Empty picks int8_float16 on a GPU and int8 on a CPU |
| `WHISPER_MODEL` | `small` | Local model size (tiny, base, small, medium), or the API's model name when WHISPER_PROVIDER is set |
| `WHISPER_HOTWORDS` | `Cinder` | Names and words she should hear right, separated by commas. Leave it off to use BOT_NAME and BOT_ALIASES |
| `WHISPER_IDLE_SECONDS` | `120` | Seconds without speech before the local model leaves memory |
| `WHISPER_PROVIDER` | `local` | Use an API for speech to text: openai, groq, together or custom |
| `WHISPER_BASE_URL` | empty | API address, only custom needs it |
| `WHISPER_API_KEY` | empty | API key for WHISPER_PROVIDER |
| `WHISPER_LANGUAGE` | `en` | Language sent to the API |
| `WHISPER_FORMAT` | empty | Reply format asked from the API, json or verbose_json. Empty picks one for the model |
| `WHISPER_TIMEOUT` | `30` | Seconds to wait for the API |
| `TTS_URL` | `http://127.0.0.1:7872` | Text to speech service from cinder-ui/services |
| `PIPER_DIR` | `/srv/cinder/piper` | Folder with the Piper voices |
| `TTS_VOICE` | `en_GB-jenny_dioco-medium` | Piper voice, or the API's voice name or id when TTS_PROVIDER is set |
| `TTS_PITCH` | `1.1` | Pitch, 1 leaves the voice as it is |
| `TTS_TEMPO` | `1.04` | Tempo, 1 leaves the voice as it is |
| `TTS_LENGTH_SCALE` | `0.92` | Length of the sounds in the local voice, lower talks faster |
| `TTS_PROVIDER` | `local` | Use an API for her voice: openai, groq, together, elevenlabs or custom |
| `TTS_BASE_URL` | empty | API address, only custom needs it |
| `TTS_API_KEY` | empty | API key for TTS_PROVIDER |
| `TTS_MODEL` | empty | Model name at TTS_PROVIDER. Empty uses the provider's usual one |
| `TTS_SPEED` | `1.0` | Speed asked from the API |
| `TTS_CHAIN` | `on` | Run the API voice through her pitch and tempo effects, needs ffmpeg |
| `TTS_INSTRUCTIONS` | empty | Style notes for OpenAI voices, for example playful, a little sleepy |
| `TTS_FORMAT` | empty | Audio format asked from the API, pcm or wav. Empty picks one for the provider |
| `TTS_RATE` | `24000` | Sample rate of pcm audio from the API |
| `TTS_TIMEOUT` | `45` | Seconds to wait for the API |
| `VOICE_SILENCE_MS` | `550` | Milliseconds of silence that end someone's turn |
| `BARGE_MS` | `900` | Milliseconds someone has to talk over her before she stops |
| `VOICE_JOIN` | `anyone` | Who can get her into a voice call: anyone, owner or off. With owner she doesn't join by herself either |
| `VOICE_CHANNELS` | empty | Voice channel ids she may join, separated by commas. Empty means all of them |
| `VOICE_STUBBORN` | `0.65` | Chance she keeps talking when someone talks over her, 0 to 1 |
| `VOICE_MAX_REPLIES` | `7` | Most spoken replies per minute |
| `API_RETRIES` | `3` | Tries per request for hosted speech and voice |

### Pictures

| key | default | what it does |
|---|---|---|
| `IMAGE_URL` | `http://127.0.0.1:7870` | Picture service from cinder-ui/services, it needs an NVIDIA GPU |
| `IMAGE_CHECKPOINT` | empty | SDXL checkpoint file, the local service can't draw without one. For example /srv/cinder/checkpoints/animagine-xl-4.0.safetensors |
| `IMAGE_OFFLOAD` | `on` | Move parts of the picture model to RAM while they rest: on, off or full. full needs the least GPU memory and is the slowest |
| `IMAGE_IDLE_SECONDS` | `180` | Seconds without pictures before the model leaves the GPU |
| `IMAGE_REF_FREE_MB` | `2500` | Free GPU memory in MB needed before reference pictures are used |
| `IMAGE_LOAD_TIMES` | `/srv/cinder/image_load_times.json` | File that remembers how long loading takes, for the progress bar |
| `LOOK_FILE` | empty | Text file with her looks. Empty uses look.txt next to persona.md |
| `LOOK_LORA` | `/srv/cinder/loras/cinder_look.safetensors` | LoRA with her looks for the local service, skipped when the file isn't there |
| `LOOK_LORA_SCALE` | `0.8` | Strength of that LoRA, 0 to 1 |
| `LOOK_LORA_TIERS` | `sfw` | Picture tiers that use it |
| `IMAGE_PROVIDER` | `local` | Use an API for pictures: openai, together or custom |
| `IMAGE_BASE_URL` | empty | API address, only custom needs it |
| `IMAGE_API_KEY` | empty | API key for IMAGE_PROVIDER |
| `IMAGE_MODEL` | empty | Model name at IMAGE_PROVIDER. Empty uses the provider's usual one |
| `IMAGE_SIZE` | empty | Force one size, for example 1024x1024 |
| `IMAGE_QUALITY` | empty | Quality setting passed to OpenAI: low, medium or high |
| `IMAGE_STEPS` | `0` | Steps sent to the API, 0 leaves it to the provider |
| `IMAGE_MAX_PER_HOUR` | `20` | Most hosted pictures per hour, keeps the bill small |
| `IMAGE_NEGATIVE` | empty | Send the negative prompt to the API, on or off. Empty means on for together only |
| `IMAGE_TIMEOUT` | `180` | Seconds to wait for the API |

### Desktop, avatar and browser

| key | default | what it does |
|---|---|---|
| `CINDER_DESKTOP` | `on` | Her own Linux desktop: screenshots, apps, painting, games. Unset means on, this file starts with it off because it needs scripts/ setup first |
| `CINDER_AVATAR` | `on` | Animated avatar with scenes and outfits. Without it she only loses the avatar page |
| `CINDER_BRIDGE` | `on` | Bridge that the browser extension and games connect to |
| `CINDER_SHELL` | `on` | Lets her run commands on her own Linux user. Unset means on, this file starts with it off because it needs scripts/ setup first |
| `CINDER_MEMORY` | `on` | Lets her keep notes about people and use them. /cinder forget works either way |
| `TOOLS_OFF` | empty | Things she can never do, as tool names or groups separated by commas. Groups: web, pictures, voice, memory, shell, desktop, games, messaging, profile, avatar, watch, moods, helper, reactions, context |
| `TOOLS_ONLY` | empty | The other way around, only these are left and everything else is off. She can always talk |
| `CINDER_BRIDGE_BIND` | `127.0.0.1` | Address the bridge listens on. Anything but this machine needs CINDER_BRIDGE_TOKEN |
| `CINDER_BRIDGE_PORT` | `8000` | Port of the bridge |
| `CINDER_BRIDGE_TOKEN` | empty | Password for the bridge, 16 characters or more. Make one with: openssl rand -hex 24 |
| `CINDER_BRIDGE_ORIGINS` | empty | Web pages that may connect without the token, separated by commas, for example https://game.example.com |
| `CINDER_BRIDGE_CHANNEL` | empty | Channel id where she may talk about the game. Empty means only in a voice call |
| `CINDER_BRIDGE_SAY` | `off` | Let games make her talk in chat |
| `CINDER_BRIDGE_COOLDOWN` | `20` | Seconds between things a game can make her say |
| `CINDER_BRIDGE_MAX_BYTES` | `131072` | Largest message the bridge takes, in bytes |
| `CINDER_BRIDGE_MAX_CLIENTS` | `8` | Most games and extensions connected at once |
| `DESKTOP_DISPLAY` | `:2` | X display of her desktop |
| `DESKTOP_XAUTH` | empty | Xauthority file for that display |
| `DESKTOP_APPS` | empty | List of apps she can open. Empty uses desktop_apps.json next to persona.md |
| `DESKTOP_AUTO_MAX` | `on` | Maximize apps when she opens them |
| `SCREEN_DISPLAY` | empty | X display for screenshots. Empty uses DESKTOP_DISPLAY |
| `SCREEN_XAUTH` | empty | Xauthority file for screenshots. Empty uses DESKTOP_XAUTH |
| `EYES_SOURCES` | `desktop` | What she watches in the background: desktop, or a camera like cam:/dev/video0 or cam:http://camera.example.com/snap.jpg |
| `EYES_INTERVAL` | `4` | Seconds between looks |
| `AVATAR_DIR` | empty | Folder with the avatar art. Empty uses data/avatar, then /srv/cinder/avatar |
| `WEB_AVATAR_TOKEN` | empty | Fixed token for the avatar page. Empty makes one you can renew on the dashboard |
| `AVATAR_LAN_HOST` | empty | Host name shown in the avatar link for other devices at home. Empty uses WEB_BIND |
| `SELKIES_PORT` | `8083` | Port of the optional Selkies remote screen |
| `SELKIES_UNIT` | empty | systemd unit of that screen. Empty uses the one from scripts/selkies-her-desktop.sh |

### Games

| key | default | what it does |
|---|---|---|
| `GAME_PROFILES` | empty | Folder with game profiles. Empty uses data/game_profiles |
| `CAPTURE_FPS` | `15` | Frames per second she sees while playing |
| `CAPTURE_W` | `640` | Width of those frames in pixels |
| `FRAME_STALE_MS` | `1500` | Milliseconds before a frame is too old to act on |
| `VISION_EDGE` | `704` | Longest side of frames sent to the vision model |
| `GAME_MEM_FLOOR_MB` | `700` | Free RAM in MB needed to start a game |
| `LAUNCHER_ALLOW_NEW_PRIVS` | `off` | Allow launchers that need new privileges, such as flatpak |
| `MC_PACKS_DIR` | `/srv/cinder/minecraft/packs` | Minecraft mod packs she may use |
| `MC_PROFILES_DIR` | empty | Modrinth profiles folder. Empty uses the flatpak one in her home |

### Dashboard

| key | default | what it does |
|---|---|---|
| `WEB_KEY` | empty | Password between your reverse proxy and the dashboard. Empty means no dashboard. Make one with: openssl rand -hex 24 |
| `WEB_PORT` | `8088` | Port of the dashboard |
| `WEB_BIND` | `127.0.0.1` | Address it listens on. Keep 127.0.0.1 unless the proxy is on another machine |
| `BASE_PATH` | `/cinder` | Path of the dashboard. Leave it empty (BASE_PATH=) to serve it at / |
| `WEB_OWNER_USER` | `ned` | Login name your proxy sends as Remote-User. Other names are turned away |
| `WATCH_IDLE_SECS` | `120` | Seconds without a frame before a shared screen is dropped |
| `WATCH_MAX_MINUTES` | `180` | Longest screen share in minutes |

### Public site and Discord Activity

| key | default | what it does |
|---|---|---|
| `SITE_HOST` | `cinder.example.com` | Host name of the public site |
| `DISCORD_CLIENT_ID` | empty | Application id from the Discord developer page, for logging in on the site and in the Activity |
| `DISCORD_CLIENT_SECRET` | empty | Client secret from OAuth2 on the same page |
| `DISCORD_REDIRECT_URI` | empty | Redirect used by the Activity, for example https://cinder.example.com/activity/ |
| `DISCORD_SITE_REDIRECT` | empty | Redirect used by the site. Empty uses https://SITE_HOST/auth/callback |
| `DISCORD_INVITE_URL` | empty | Invite link shown on the site, for example https://discord.gg/example |
| `SITE_PKCE` | `off` | Extra login check (PKCE), turn it on in the Discord app too |
| `SITE_SIGNING_KEY` | empty | Key that signs site logins. Empty makes one and keeps it in the database |
| `ACTIVITY_SIGNING_KEY` | empty | Key that signs Activity logins. Empty makes one and keeps it in the database |
| `ACTIVITY_DEV` | `off` | Fake logins for working on the Activity. Never turn this on for a real server |
| `ACTIVITY_BLOCK` | empty | Window titles that hide her screen share, separated by commas |
| `ACTIVITY_STREAM` | `on` | Show her screen as video in the Activity |
| `ACTIVITY_STREAM_FPS` | `30` | Video frames per second |
| `ACTIVITY_STREAM_HEIGHT` | `720` | Video height, 720 or 1080 |
| `ACTIVITY_STREAM_KBPS` | `4000` | Video bitrate in kbit/s |
| `AUTO_SHARE` | `on` | Start sharing her screen by herself when people are around |

### How she talks

| key | default | what it does |
|---|---|---|
| `PING_HOURS` | `2` | Hours between the pings she may send on her own |
| `REPLY_COOLDOWN` | `45` | Seconds she stays out of a chat nobody asked her into after her last message there. Pings and replies always get through |
| `CONVO_SECS` | `150` | Seconds she keeps following a chat after her last reply |
| `CONVO_MAX_SECS` | `360` | Longest she follows one chat, in seconds |
| `TALK_QUIET_SECS` | `7200` | Seconds she stays quiet after being told to |
| `TALK_REACT` | `0.3` | Chance to answer with a reaction, 0 to 1 |
| `TALK_REPLIES` | `4` | Most replies nobody asked for per channel in 10 minutes |
| `AWARE_JOIN_GREET` | `off` | Greet people who join the server |
| `TALK_FIRST` | `on` | Lets her talk without being asked: start chats, join in, hop into calls |
| `TALK_PRESET` | `normal` | How much she does that: quiet, normal or chatty |
| `TALK_ABOUT_HER` | `0.08` | Chance she joins in when people talk about her and not to her, 0 to 1 |
| `USER_REPLIES_PER_HOUR` | `0` | Most replies one person gets per hour, you have no limit. 0 turns it off |
| `REPLY_MAX_CHARS` | `0` | Longest message she sends, in characters. 0 has no limit |
| `STATUS_COOLDOWN_S` | `120` | Seconds between changes of her Discord status |
| `INITIATIVE_BASE` | `0.004` | Chance per check that she starts a chat |
| `INITIATIVE_MAX_P` | `0.12` | Highest that chance can climb |
| `INITIATIVE_GAP` | `40` | Minutes between chats she starts in a channel |
| `INITIATIVE_PER_HOUR` | `3` | Most chats she starts per hour |
| `INITIATIVE_BACKOFF` | `600` | Seconds she waits after being ignored |
| `INITIATIVE_TICK` | `10` | Seconds between checks |
| `INITIATIVE_SKIP` | empty | Channel ids she never starts chats in, separated by commas |
| `INITIATIVE_CROWD_SECS` | `180` | Seconds people must be in a call before she thinks about joining |
| `INITIATIVE_HELLO_P` | `0.3` | Chance to say hi after she joins a call by herself |
| `INITIATIVE_GREET_P` | `0.2` | Chance to greet someone who joins the call she's in |
| `INITIATIVE_JOIN_P` | `0.02` | Chance per check to join a voice call by herself |
| `INITIATIVE_JOIN_HOURS` | `3` | Hours between calls she joins by herself |
| `INITIATIVE_CHIME_X` | `8` | How much more likely she is to join a running chat than to start one |
| `INITIATIVE_CHIME_MAX_P` | `0.3` | Highest chance to join a running chat |
| `INITIATIVE_CHIME_GAP` | `420` | Seconds between chats she joins |
| `INITIATIVE_CHIME_PER_HOUR` | `4` | Most chats she joins per hour |
| `INITIATIVE_VOICE_P` | `0.01` | Chance per check to say something in a call |
| `INITIATIVE_VOICE_GAP` | `300` | Seconds between those |
| `INITIATIVE_VOICE_PER_HOUR` | `6` | Most of those per hour |

### Memory

| key | default | what it does |
|---|---|---|
| `MEMORY_PER_PERSON` | `60` | Notes she keeps per person |
| `MEMORY_NOTES_CHARS` | `1800` | Characters of notes added to each reply |
| `MEMORY_REFLECT` | `on` | Let her write her own notes from the chat |
| `MEMORY_REFLECT_EVERY` | `20` | Minutes between those note rounds |
| `MEMORY_REFLECT_MIN` | `15` | New messages needed for a round |
| `MEMORY_REFLECT_TIMEOUT` | `120` | Seconds a round may take |
| `CHAT_KEEP_DAYS` | `0` | Days she keeps the chat log, older messages get deleted for good. 0 keeps everything |

### Output filter

| key | default | what it does |
|---|---|---|
| `FILTER_MODEL` | empty | Small model that double checks what she says, for example qwen3:0.6b. Empty keeps the word lists only |
| `FILTER_PROVIDER` | `ollama` | Same as LLM_PROVIDER, for the filter |
| `FILTER_BASE_URL` | empty | API address for the filter, only custom needs it |
| `FILTER_API_KEY` | empty | API key for the filter |
| `FILTER_DISABLE` | empty | Filter presets to switch off, separated by commas. The locked ones stay on |
| `FILTER_ENABLE` | empty | Filter presets that are always on, no matter what the dashboard says. For example invites_links |
| `FILTER_WORDS` | empty | Words or phrases she never says, separated by commas |

### Training

| key | default | what it does |
|---|---|---|
| `TRAIN_BASE_PATH` | empty | Folder with the base model from cinder-ui/scripts/get_base_model.sh. Empty means no training |
| `TRAIN_AUTO` | `on` | Train by herself in quiet hours once there is enough new chat. It needs TRAIN_BASE_PATH, and only people who said yes are used |
| `TRAIN_PYTHON` | `python3` | Python with the training packages, for example /srv/cinder/venv-train/bin/python |
| `TRAIN_LLAMA_DIR` | `/srv/cinder/train/llama.cpp` | llama.cpp folder, used to turn the result into an Ollama model |
| `TRAIN_KEEP_DIR` | `/srv/cinder/train/adapters-kept` | Where finished adapters are kept |
| `TRAIN_DISK_PATH` | `/srv/cinder` | Disk that is checked for free space |
| `TRAIN_MIN_DISK_GB` | `10` | Free disk in GB needed to start |
| `TRAIN_MIN_VRAM_MB` | `9000` | Free GPU memory in MB needed to start |
| `TRAIN_MIN_MESSAGES` | `10000` | New messages needed between automatic runs |
| `TRAIN_MIN_HOURS` | `48` | Hours between automatic runs |
| `TRAIN_WINDOW_HOURS` | `3` | Hours of quiet an automatic run looks for, 1 to 12 |
| `TRAIN_DEFAULT_WINDOW` | `3-8` | Hours of the day to use until she knows when the server is quiet |
| `TRAIN_QUANT` | `Q4_K_M` | Quantization of the finished model |
| `TRAIN_PROMOTE` | `merge` | How the result goes live: merge or adapter. Current Ollama needs merge |
| `TRAIN_PREFLIGHT` | `1` | Check the training data before the long run, 1 or 0 |
| `TRAIN_SCALES` | `1` | Pick the best strength for the new adapter, 1 or 0 |
| `TRAIN_TOOLGATE` | `1` | Test tool calls before the model goes live, 1 or 0 |
| `TRAIN_DRY` | `0` | Only plan the run and stop, 1 or 0 |
| `TRAIN_FAST` | `1` | Faster batches and merging, 1 or 0 |

### Training recipe

| key | default | what it does |
|---|---|---|
| `TRAIN_RECIPE` | `3` | Recipe version: 1, 2 or 3. See docs/training.md in cinder-ui for all of these |
| `TRAIN_LR` | `0.00002` | Learning rate |
| `TRAIN_RANK` | `8` | LoRA rank |
| `TRAIN_ALPHA` | `8` | LoRA alpha |
| `TRAIN_DROPOUT` | `0.1` | LoRA dropout |
| `TRAIN_TARGETS` | `q_proj,k_proj,v_proj,o_proj,gate_proj,up_proj,down_proj` | Layers that get trained |
| `TRAIN_WD` | `0.01` | Weight decay |
| `TRAIN_WARMUP` | `0.1` | Part of the run used to warm up |
| `TRAIN_CLIP` | `1.0` | Gradient clipping |
| `TRAIN_EPOCHS` | empty | Passes over the data. Empty picks 1 or 2 |
| `TRAIN_MIN_STEPS` | `80` | Fewest training steps |
| `TRAIN_BUDGET_MIN` | `55` | Minutes the run should fit in |
| `TRAIN_EST_TPS` | `640` | Tokens per second your GPU trains, used for the plan |
| `TRAIN_MAX_LEN` | `7168` | Longest example in tokens |
| `TRAIN_MAX_EXAMPLES` | `0` | Most examples, 0 has no limit |
| `TRAIN_BATCH_ROWS` | `4` | Examples per batch |
| `TRAIN_BATCH_TOKENS` | `4096` | Tokens per batch |
| `TRAIN_HELDOUT` | `40` | Examples kept out to test on |
| `TRAIN_EVALS` | `6` | Tests during the run |
| `TRAIN_EVAL_BATCH` | `4` | Examples per test batch |
| `TRAIN_PATIENCE` | `3` | Tests without progress before it stops early |
| `TRAIN_MIN_GAIN` | `0.05` | Smallest improvement that counts |
| `TRAIN_LEAK_TOL` | `0.005` | Rise in leaked tool text that still passes |
| `TRAIN_CAT_MIN` | `8` | Fewest examples per kind of tool |
| `TRAIN_SPEED_EVERY` | `5` | Steps between speed lines in the log |
| `TRAIN_FULL_TOOLS` | `0` | Give every example the full tool list, 1 or 0. Recipe 1 only |
| `TRAIN_LIGER` | `0` | Use liger-kernel if it's installed, 1 or 0 |
| `TRAIN_SMOKE` | `0` | Very short test run, 1 or 0 |

### Advanced

| key | default | what it does |
|---|---|---|
| `CINDER_ROOT` | empty | Folder with persona.md, desktop_apps.json and data/. Empty uses the folder of the cinder binary |
| `CINDER_UI` | empty | Folder with the web pages. Empty uses ui/ in CINDER_ROOT |
| `CINDER_CONFIG` | empty | Settings file for how she behaves. Empty uses cinder.toml next to cinder.env. Make one with: cinder config init |
| `MAINTENANCE_FILE` | `/srv/cinder/maintenance` | While this file exists she answers that she's in maintenance |
| `LOG_FILE` | empty | File that gets a copy of her log, with the time in front of every line |
| `PFP_PATH` | `/srv/cinder/home/cinder/pfp.png` | Her profile picture, uploaded to Discord when the file changes |
| `RPC_STATE` | `/srv/cinder/rpc/activity.json` | File with her current game, for the Discord status |
| `ACTIVITY_TZ` | `America/Chicago` | Time zone for her usage stats and training times |
| `VOICE_DEBUG` | `off` | Log voice packets and keep recordings, for debugging |
| `VOICE_DEBUG_DIR` | `/srv/cinder/tmp/voice-debug` | Where those recordings go |
| `HF_HOME` | empty | Hugging Face download folder for the services. Empty uses ~/.cache/huggingface |
| `CINDER_PROBE_TOKEN` | empty | Bot token for tools/Cinder.Probe, a separate test bot |
| `AVATAR_WORK` | `/srv/cinder/tmp/avatar/build` | Working folder of avatar_tools in cinder-ui |
| `AVATAR_OUT` | `/srv/cinder/avatar` | Where avatar_tools puts the finished art |
| `CINDER_SRC` | `/tmp/cw` | Source pictures for activity_assets in cinder-ui |

## Keys an installer writes

These cover every setup above. Anything else can be left out.

- always: `DISCORD_TOKEN`, `ALLOWED_GUILD_ID`, `OWNER_ID`, `OLLAMA_URL`, `LOCAL_MODEL`, `VISION_MODEL`
- worth asking for: `BOT_NAME`, `OWNER_NAME`, `BOT_TIMEZONE`. Leave them out to keep the defaults, but then she calls her owner ned
- where things are: `CINDER_ROOT`, `CINDER_UI`, `CINDER_CONFIG`, `HF_HOME`
- switches: `CINDER_DESKTOP`, `CINDER_AVATAR`, `CINDER_BRIDGE`, `CINDER_SHELL`, `CINDER_MEMORY`. Write `CINDER_DESKTOP=off` and `CINDER_SHELL=off` on a server without her desktop, leaving them out means on
- limits: `CHANNELS_ONLY`, `VOICE_JOIN`, `DM_MODE`, `TOOLS_OFF`
- slow machines: `LLM_TIMEOUT`, `DECIDE_TIMEOUT`, `CONTEXT_TOKENS`, `OLLAMA_NUM_CTX`, `KEEP_WARM`
- smaller or bigger GPUs: `VRAM_BUDGET_MB`, the card's memory in MB
- hosted chat: `LLM_PROVIDER`, `LLM_BASE_URL`, `LLM_API_KEY`, `LLM_MODEL`, the same with `HELPER_`, and `VISION_PROVIDER`, `VISION_BASE_URL`, `VISION_API_KEY`
- speech to text: `WHISPER_URL`, `WHISPER_DEVICE`, `WHISPER_COMPUTE`, `WHISPER_MODEL`, `WHISPER_HOTWORDS`, `WHISPER_PROVIDER`, `WHISPER_BASE_URL`, `WHISPER_API_KEY`
- voice: `TTS_URL`, `PIPER_DIR`, `TTS_VOICE`, `TTS_PROVIDER`, `TTS_BASE_URL`, `TTS_API_KEY`, `TTS_MODEL`
- pictures: `IMAGE_URL`, `IMAGE_CHECKPOINT`, `IMAGE_PROVIDER`, `IMAGE_BASE_URL`, `IMAGE_API_KEY`, `IMAGE_MODEL`
- desktop: `DESKTOP_DISPLAY`, `SCREEN_DISPLAY`, `DESKTOP_XAUTH`
- bridge: `CINDER_BRIDGE_BIND`, `CINDER_BRIDGE_PORT`, `CINDER_BRIDGE_TOKEN`
- dashboard: `WEB_KEY`, `WEB_PORT`, `WEB_BIND`, `BASE_PATH`, `WEB_OWNER_USER`
- public site: `SITE_HOST`, `DISCORD_CLIENT_ID`, `DISCORD_CLIENT_SECRET`, `DISCORD_REDIRECT_URI`

An installer only has to write `cinder.env`. If it also runs `./cinder config init --env <file>`, people get a `cinder.toml` to play with. A setting that's in `cinder.env` wins over that file, so leave out the ones the user didn't pick.

Once the files from `cinder-ui` are in `CINDER_ROOT`, run `./cinder config check --env <file>`. Before that it reports a missing `persona.md`. Exit code 0 means she can start, 78 means something needs fixing.
