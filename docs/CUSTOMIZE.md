# Make her yours

You don't have to touch any code for this. Make the settings file once:

```
./cinder config init
```

Now you have a `cinder.toml` next to `cinder.env`. Everything in it is explained and switched off. Copy what you like from below, check it with `./cinder config check`, then restart her. [CONFIG.md](CONFIG.md) has the full list of settings.

Put each setting under its section only once. If you copy two examples that both have a `[tools]` part, merge them into one.

## Give her another name

```
[her]
bot_name = "Luna"
bot_aliases = ["loona", "moony"]
owner_name = "Alex"
bot_timezone = "Europe/Berlin"
```

She answers to Luna now and calls herself that. `bot_aliases` are nicknames, or words that speech to text writes when someone says her name in a call. `owner_name` is what she calls you.

The settings don't change the Discord side. Rename the app and give it a new picture on the [Discord developer page](https://discord.com/developers/applications). Her commands stay `/cinder`, and the dashboard still says Cinder.

## Change her personality

For a small change, add a few lines to what's already there:

```
[her]
prompt_extra = """
You love trains and you bring them up whenever you can.
You never use emojis.
"""
reply_length = "short"
```

For someone new, write your own file. Put it next to `persona.md` and point her at it:

```
[her]
bot_name = "Luna"
persona_file = "luna.md"
examples_file = "tone.txt"
moods = false
swearing = false
```

`luna.md` is plain text about who she is, how she talks and what she never does. Have a look at `persona.md` for how much detail helps. How she looks in pictures is in `appearance.md`.

The examples matter as much as the persona, because she sees a few of them with every message. The built-in ones are sarcastic, so a calm character needs her own. `tone.txt` has two lines per example:

```
them: how was your day
you: quiet, I read by the window
them: tell me a joke
you: I only know one and it's about a train that's late
```

`moods = false` turns off the changing moods and running jokes. `bot_language = "German"` makes her write in German. Commands like "join the call" and "remember that" are only recognized in English for now.

## Keep her in a few channels

She lives in one server, the one in `ALLOWED_GUILD_ID`. This keeps her to a few channels in it:

```
[where]
channels_only = [100000000000000005, 100000000000000006]
dm_mode = "owner"
```

The other channels don't exist for her, she doesn't read or remember them. A category id covers all channels in it, and a channel covers its threads. With `dm_mode = "owner"` only you can chat with her in DMs.

Voice calls have their own list, `voice_channels`. `voice_join = "off"` keeps her out of calls altogether.

## Keep her quiet

This way she only talks when someone pings her, replies to her or says her name:

```
[where]
channels_default = "mention"

[talking]
talk_first = false
```

It can also be different per channel:

```
[where]
channels_mention = [100000000000000005]
channels_silent = [100000000000000006]
channels_chat = [100000000000000007]
channels_off = [100000000000000008]
```

| mode | reads along | answers pings | joins in by herself | uses tools |
|---|---|---|---|---|
| normal | yes | yes | yes | yes |
| chat | yes | yes | yes | only reactions |
| mention | yes | yes | no | yes |
| silent | yes | no | no | no |
| off | no | no | no | no |

In a busy server you can also limit how often one person gets an answer:

```
[talking]
user_replies_per_hour = 20
reply_cooldown = 300
talk_preset = "quiet"
reply_max_chars = 300
```

## Turn off everything risky

This leaves her chatting, reacting and drawing pictures. She can't go on the web, run commands, use a desktop, message people for others, change her profile, join calls or keep notes about anyone.

```
[tools]
tools_only = ["pictures", "reactions"]
cinder_memory = false
cinder_shell = false
cinder_desktop = false
cinder_bridge = false

[voice]
voice_join = "off"

[memory]
chat_keep_days = 30
```

If you made `cinder.env` from the example, `CINDER_SHELL=off` and `CINDER_DESKTOP=off` are already in there.

`tools_off` works the other way around, she keeps everything except what you list. Both take groups and single tools:

| group | what's in it |
|---|---|
| web | searching, reading pages, posting pictures from the web |
| pictures | drawing, and using a drawing as her profile picture |
| voice | joining and leaving calls, changing her voice |
| memory | saving, looking up and forgetting notes |
| shell | running commands on her computer |
| desktop | using her own desktop, painting, screenshots |
| games | Steam, Roblox and Minecraft |
| messaging | reading other channels, passing on messages, DMs |
| profile | changing her status, bio, name and pictures |
| avatar | her face, outfit and background on the avatar page |
| watch | looking at a screen someone shares |
| moods | changing her own mood |
| helper | asking a bigger model for hard questions |
| reactions | emoji reactions |
| context | pinning or hiding messages in her own memory of a chat |

These settings are about what she can do, on her own or when someone asks in chat. The buttons on your dashboard still work for you.

Her filter against slurs and worse is on without any of this. To make it stricter:

```
[filter]
filter_words = ["pineapple pizza"]
filter_enable = ["invites_links"]
```

`chat_keep_days` deletes older messages for good. She only trains on people who said yes, and there's no setting that changes that.

## A small computer without a GPU

```
[model]
local_model = "qwen3:1.7b"
vision_model = ""
llm_timeout = 300
decide_timeout = 90
context_tokens = 4096
ollama_num_ctx = 4096
context_messages = 40
tool_rounds = 3

[tools]
tools_off = ["pictures", "watch", "games", "desktop"]
cinder_desktop = false

[voice]
whisper_model = "base"
whisper_device = "cpu"
```

`cinder.env` wins over this file, and the example already has a `LOCAL_MODEL` line in it. Change it there or remove it. `config check` tells you when a setting is in both files.

`whisper_model` and `whisper_device` are for the speech service. If that has its own `cinder.env`, put them there.
