# Deploy notes

This is roughly how my setup is laid out. Hosts, ids and paths are placeholders: `cinder-host` is the machine she runs on, `ned` is the owner's admin login there, `example.com` / `example.net` are the public names, `192.0.2.x` / `198.51.100.x` are LAN addresses.

## Machines

`cinder-host` is one Linux VM (Ubuntu or Debian) with a GPU passed through, a 16 GB card in the reference setup. The bot, Ollama, the image / Whisper / TTS services and her desktop all run on it, and everything lives under `/srv/cinder` so the root disk stays small.

In front of it is a reverse proxy, any host running Caddy or nginx, with an auth layer (forward_auth to Authelia or similar) for the owner-only parts. Nothing else should be able to reach the bot's ports.

Then there's your workstation, where you build and push from.

## Users and folders on cinder-host

| account | what runs as it |
|---|---|
| `ned` (owner/admin) | the bot service `cinder-cs.service`, deploys, sudo |
| `cinder` | her desktop session (`:2`), her browser, games, her terminal tool; no sudo, own slice with memory limits |
| `ollama` | Ollama |

```
/srv/cinder/app          Python repo checkout (cinder-ui): persona.md, look files, desktop_apps.json, services/, data/
/srv/cinder/app/data     SQLite db, images, avatar, refs (never in git)
/srv/cinder/cs           published C# bot (this repo, scripts/build.sh output) + ui/ copied from cinder-ui
/srv/cinder/cs/cinder-cs.env   bot settings (see cinder.env.example), mode 600
/srv/cinder/venv-bot     Python venv for the training scripts the bot calls
/srv/cinder/venv-services  venv for the image / Whisper / TTS servers
/srv/cinder/venv-train   training venv (torch, transformers, peft)
/srv/cinder/train        base model, llama.cpp, kept adapters
/srv/cinder/home/cinder  her home
/srv/cinder/ollama       Ollama model store
```

## The bot service

`/etc/systemd/system/cinder-cs.service` (sketch):

```
[Unit]
Description=Cinder (C#)
After=network-online.target ollama.service
Wants=network-online.target

[Service]
User=ned
WorkingDirectory=/srv/cinder/cs
EnvironmentFile=/srv/cinder/cs/cinder-cs.env
Environment=CINDER_ROOT=/srv/cinder/app
Environment=CINDER_UI=/srv/cinder/cs/ui
Environment=TRAIN_PYTHON=/srv/cinder/venv-bot/bin/python
ExecStart=/srv/cinder/cs/cinder
Restart=on-failure
RestartSec=10
RestartPreventExitStatus=78

[Install]
WantedBy=multi-user.target
```

Exit code 78 means a setting in the env file is wrong, so systemd shouldn't keep retrying. The service log says which one.

Settings in the unit win over a `cinder.env` in `CINDER_ROOT`, but anything only that second file sets still counts. To check the same mix by hand before a restart:

```
cd /srv/cinder/cs
set -a; . ./cinder-cs.env; CINDER_ROOT=/srv/cinder/app; CINDER_UI=/srv/cinder/cs/ui; set +a
./cinder config check
```

The publish folder also needs `libdave.so` (DAVE voice encryption) and a `libopus.so` symlink to the system libopus. Restarting drops her from voice, so look at the voice state on the dashboard first.

## Models and GPU services

Ollama listens on `127.0.0.1:11434` with the chat model (`LOCAL_MODEL`, something in the Qwen3 8B class, or her own `cinder-<stamp>` build once she's trained), a small vision model (`VISION_MODEL`) and, if you want, a tiny filter model. Hard questions can go to DeepSeek (`DEEPSEEK_API_KEY`).

The image server (`127.0.0.1:7870`), Whisper (`:7871`) and TTS (`:7872`) are FastAPI apps from `cinder-ui/services`. `services/install.sh` installs the `cinder-image` and `cinder-whisper` units. `cinder-tts.service` is in the same folder, change its paths to yours and copy it over by hand. They load on the first request and unload when idle.

They all share one GPU. The bot keeps a VRAM budget and throws out whatever model was used longest ago, except the chat model, which is pinned. Training and the GPU desktop take a lease so nothing else loads while they run.

## Her desktop

It's a separate X display, `:2`, owned by `cinder`. By default that's Xvfb + XFCE, and `scripts/desktop-gpu.sh` switches it to a GPU Xorg. The bot reads its Xauthority cookie through an ACL.

The bot drives it with xdotool, wmctrl, tesseract and ffmpeg. Games run through Steam, Sober (Roblox) and the Modrinth App (flatpak). The optional parts are installed by `scripts/steam-setup.sh`, `scripts/rpc-setup.sh` and `scripts/selkies-her-desktop.sh`, each with `--dry` / `--check`.

Her terminal and desktop tools refuse anything outside her own account, the guard lists are in `Tools/`.

## Web exposure

The dashboard is Kestrel on `WEB_BIND:WEB_PORT` (default `127.0.0.1:8088`), mounted under `BASE_PATH` (`/cinder`). Your proxy adds `X-Cinder-Key: <WEB_KEY>` and has to sit behind owner-only auth. The bot rejects requests where `Remote-User` isn't `WEB_OWNER_USER`.

For the public site and Discord Activity, proxy the whole of `SITE_HOST` (e.g. `cinder.example.com`) to the bot. It does its own Discord OAuth login (`DISCORD_CLIENT_ID` / `DISCORD_CLIENT_SECRET`) and checks guild membership. Paths it doesn't know on that host get a 404.

Example Caddy block for the public site:

```
cinder.example.com {
    reverse_proxy 192.0.2.10:8097 {
        flush_interval -1
    }
}
```

## Training pipeline

Once a week, or when you press the button on the dashboard, the bot exports opted-in chat plus synthetic tool-call rows and trains a 4-bit QLoRA with `train_lora.py` in `venv-train`. That gets merged into the base model, converted to GGUF with llama.cpp, quantized to Q4_K_M and built into an Ollama model from the live Modelfile. Then it has to get through an eval gate (refusals, repeats, tool-call canaries). If it passes it becomes the active model, if it fails it gets removed. More in `cinder-ui/docs/training.md`.

## Push-to-deploy

I use a bare git repo on cinder-host with a `post-receive` hook. It:

1. refuses pushes to anything but `master`, or a tree with env files, databases or keys in it
2. waits until the bot is idle (no voice call)
3. builds with `scripts/build.sh` into a fresh folder, runs the fast test subset, swaps the folder in and restarts `cinder-cs`
4. keeps the previous build so you can roll back with one command, and logs every deploy

Secrets never travel through git: `cinder-cs.env` stays on the host.
