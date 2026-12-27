# Deploy notes

How a Cinder deployment looks. Hosts, ids and paths are placeholders: `cinder-host` is the machine she runs on, `ned` is the owner's admin login there, `example.com` / `example.net` are the public names, `192.0.2.x` / `198.51.100.x` are LAN addresses.

## Machines

- **cinder-host**: one Linux VM (Ubuntu or Debian) with a GPU passed through (the reference setup uses a 16 GB card). It runs the bot, Ollama, the image / Whisper / TTS services and her desktop. Everything lives under `/srv/cinder` so the root disk stays small.
- **reverse proxy**: any host running Caddy (or nginx) in front of the bot, with an auth layer (forward_auth to Authelia or similar) for the owner-only parts. It is the only thing that should reach the bot's ports.
- **workstation**: where you build and push from.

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

Exit code 78 means a setting in the env file is wrong, so systemd shouldn't keep retrying. The service log says which one. Settings in the unit win over a `cinder.env` in `CINDER_ROOT`, but anything only that second file sets counts too. To check the same mix by hand before a restart:

```
cd /srv/cinder/cs
set -a; . ./cinder-cs.env; CINDER_ROOT=/srv/cinder/app; CINDER_UI=/srv/cinder/cs/ui; set +a
./cinder config check
```

The publish folder also needs `libdave.so` (DAVE voice encryption) and a `libopus.so` symlink to the system libopus. Restarting drops her from voice; check the dashboard's voice state before restarting.

## Models and GPU services

- **Ollama** on `127.0.0.1:11434`: the chat model (`LOCAL_MODEL`, a Qwen3 8B class model, after training her own `cinder-<stamp>` build), a small vision model (`VISION_MODEL`) and optionally a tiny filter model. Hard questions can go to DeepSeek (`DEEPSEEK_API_KEY`).
- **Image server** `127.0.0.1:7870`, **Whisper** `:7871`, **TTS** `:7872`: FastAPI apps from `cinder-ui/services`, installed with `services/install.sh` as `cinder-image`, `cinder-whisper`, `cinder-tts` units. They load on first request and unload when idle.
- One GPU is shared: the bot keeps a VRAM budget and evicts the least recently used model; the chat model is pinned. Training and the GPU desktop take a lease so nothing else loads meanwhile.

## Her desktop

- A separate X display `:2` (Xvfb + XFCE by default; `scripts/desktop-gpu.sh` switches it to a GPU Xorg) owned by `cinder`, with an Xauthority cookie the bot can read through an ACL.
- The bot drives it with xdotool, wmctrl, tesseract and ffmpeg; games run through Steam, Sober (Roblox) and the Modrinth App (flatpak). `scripts/steam-setup.sh`, `scripts/rpc-setup.sh` and `scripts/selkies-her-desktop.sh` install the optional parts; each has `--dry` / `--check`.
- Her terminal tool and desktop tools refuse anything outside her own account (see the guard lists in `Tools/`).

## Web exposure

- Dashboard: Kestrel on `WEB_BIND:WEB_PORT` (default `127.0.0.1:8088`), mounted under `BASE_PATH` (`/cinder`). The proxy adds `X-Cinder-Key: <WEB_KEY>` and must sit behind owner-only auth; the bot rejects requests whose `Remote-User` is not `WEB_OWNER_USER`.
- Public site and Discord Activity: `SITE_HOST` (e.g. `cinder.example.com`) is proxied as a whole to the bot; it has its own Discord OAuth login (`DISCORD_CLIENT_ID` / `DISCORD_CLIENT_SECRET`) and checks guild membership. Every other path on that host answers 404.

Example Caddy block for the public site:

```
cinder.example.com {
    reverse_proxy 192.0.2.10:8097 {
        flush_interval -1
    }
}
```

## Training pipeline

Weekly (or from the dashboard) the bot exports opted-in chat plus synthetic tool-call rows, trains a 4-bit QLoRA with `train_lora.py` in `venv-train`, merges it into the base model, converts to GGUF with llama.cpp, quantizes to Q4_K_M, builds an Ollama model from the live Modelfile and runs an eval gate (refusals, repeats, tool-call canaries). Pass: it becomes the active model; fail: it is removed. Details in `cinder-ui/docs/training.md`.

## Push-to-deploy

The reference setup uses a bare git repo on cinder-host with a `post-receive` hook:

1. refuses pushes to anything but `master`, and refuses if the tree contains env files, databases or keys;
2. checks the bot is idle (no voice call) or waits;
3. builds with `scripts/build.sh` into a fresh folder, runs the fast test subset, swaps the folder in and restarts `cinder-cs`;
4. keeps the previous build for a one-command rollback and logs every deploy.

Secrets never travel through git: `cinder-cs.env` stays on the host.
