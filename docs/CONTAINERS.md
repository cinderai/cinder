# Running Cinder in a container

This runs the bot in Docker or Podman, with nothing else installed on the machine. A container has no screen, so her desktop, games, avatar and browser bridge are off. Chat, memory, voice calls, web search and the dashboard work the same.

You need a 64-bit Intel or AMD machine, git, and either Docker or Podman. Podman works without root.

## Start her

```
git clone https://github.com/cinderai/cinder
cd cinder
sh container/run.sh
```

It works from bash, zsh and fish. The first run makes `container/cinder.env` and stops, because there's no token in it yet. Open that file and fill in `DISCORD_TOKEN`, `ALLOWED_GUILD_ID` and `OWNER_ID`. [CONFIG.md](CONFIG.md) shows where to find them. Then run the same command again:

```
sh container/run.sh
```

This time it gets [cinder-ui](https://github.com/cinderai/cinder-ui) (her persona and the dashboard pages) into a folder next to this one, builds the image, checks your settings and starts her. The first build takes a few minutes.

The script uses Docker if it's there and Podman if it isn't. If you have both and want Podman, put `env CINDER_ENGINE=podman` in front.

| command | what it does |
|---|---|
| `sh container/run.sh` | build and start |
| `sh container/run.sh logs` | follow her log |
| `sh container/run.sh config-check` | list what's wrong in `cinder.env` |
| `sh container/run.sh update` | get the newest code, rebuild, restart |
| `sh container/run.sh stop` | stop her, she keeps her memory |
| `sh container/run.sh status` | show what's running |

After changing `cinder.env`, run `sh container/run.sh` again. Your file is never overwritten.

Every rebuild leaves the old image behind, a few GB each time. `docker image prune` (or `podman image prune`) clears those.

## Where the models run

She needs a chat model from somewhere:

- **A hosted API.** Set `LLM_PROVIDER` and `LLM_API_KEY` in `cinder.env`, see [providers.md](providers.md). This is the easy one for a small server.
- **Ollama in a container.** `sh container/run.sh --ollama` starts it next to her and downloads the models named in `cinder.env`.
- **Ollama on this machine.** That's what the file points at to begin with, as `http://host.docker.internal:11434`. Ollama only listens on 127.0.0.1 by default and a container can't reach that, so start it with `OLLAMA_HOST=0.0.0.0` and keep port 11434 closed to the outside.
- **Ollama on another machine.** Set `OLLAMA_URL` to its address.

For voice calls add `--whisper`, which runs speech to text in a container. It's fine on a CPU. Her own voice needs `TTS_PROVIDER` (a hosted API) or the tts service from cinder-ui on a machine `TTS_URL` points at. Pictures work the same way with `IMAGE_PROVIDER` or `IMAGE_URL`.

The script remembers these options in `container/.env`, so you only type them once. `--bot-only` clears them.

## NVIDIA GPU

`--gpu` hands the GPU to the Ollama and Whisper containers:

```
sh container/run.sh --ollama --whisper --gpu
```

Install the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html) first. After that, for Docker:

```
sudo nvidia-ctk runtime configure --runtime=docker
sudo systemctl restart docker
```

For Podman, which uses CDI:

```
sudo nvidia-ctk cdi generate --output=/etc/cdi/nvidia.yaml
```

Run the Podman line again after a driver update.

## With compose

`container/compose.yaml` works with both. `prepare` makes `cinder.env` and copies the cinder-ui files the build needs, so run it before the first start and again after an update.

```
sh container/run.sh prepare
```

Fill in `container/cinder.env`, then check it. Compose keeps restarting her if the file is wrong, so don't skip this:

```
sh container/run.sh config-check
```

Then start her with Docker:

```
docker compose -f container/compose.yaml up -d --build
```

or with Podman:

```
podman compose -f container/compose.yaml up -d --build
```

`podman compose` needs `podman-compose` or `docker-compose` installed. Ollama and Whisper are profiles:

```
docker compose -f container/compose.yaml --profile ollama --profile whisper up -d --build
docker exec cinder-ollama ollama pull qwen3:8b
docker exec cinder-ollama ollama pull qwen2.5vl:3b
```

Set `OLLAMA_URL=http://ollama:11434` and `WHISPER_URL=http://whisper:7871` in `cinder.env` to use them. Compose takes the speech model from `container/.env` (`WHISPER_MODEL=base`), while `run.sh` reads it from `cinder.env`. For a GPU, add `-f container/gpu.docker.yaml` or `-f container/gpu.podman.yaml` after the first `-f`.

Use either compose or `run.sh`, not both at once. They share the container name and the volumes.

## Podman as a systemd service

Rootless Podman containers don't come back after a reboot unless systemd starts them. Build the image with `run.sh` first, then:

```
sh container/run.sh stop
mkdir -p ~/.config/containers/systemd
cp container/podman/cinder.container container/cinder.env ~/.config/containers/systemd/
systemctl --user daemon-reload
systemctl --user start cinder
loginctl enable-linger
```

From then on she's `systemctl --user status cinder` and `journalctl --user -u cinder -f`, and her settings are the copy in `~/.config/containers/systemd/cinder.env`. This runs the bot alone, without the Ollama and Whisper containers. It needs Podman 4.9 or newer.

## What gets kept

| volume | what's in it |
|---|---|
| `cinder-data` | her memory, pictures and dashboard settings |
| `cinder-config` | `persona.md`, `appearance.md`, `look.txt`, `desktop_apps.json`, `cinder.toml` |
| `cinder-ollama` | downloaded chat models |
| `cinder-whisper` | the speech model |

The persona files are copied in on the first start and then left alone, so edits stay through updates. Stop her before a backup:

```
sh container/run.sh stop
docker run --rm -v cinder-data:/data -v "$PWD":/out alpine tar czf /out/cinder-data.tar.gz -C /data .
```

With Podman write `podman` there, and `-v "$PWD":/out:Z` on Fedora or anything else with SELinux. Named volumes get the right label by themselves. If you swap one for a folder of your own, add `:Z` to it, and with rootless Podman `:Z,U` so she can write there.

## Dashboard

Set `WEB_KEY` in `cinder.env` to a long random string. The dashboard is then on `127.0.0.1:8088` of the machine, never on the network by itself. A browser that opens it directly gets "unauthorized", because it wants a reverse proxy with a login in front that adds the key, see [DEPLOY-NOTES.md](DEPLOY-NOTES.md). To use another port, put `CINDER_WEB_PORT=9000` in `container/.env`. `WEB_PORT` and `WEB_BIND` do nothing in a container.

## Change how she behaves

Her name, channels and tools are in `cinder.toml`, which lives in her config volume. Make it, edit a copy and put it back:

```
docker exec cinder entrypoint.sh config init
docker cp cinder:/cinder/cinder.toml .
docker cp cinder.toml cinder:/cinder/cinder.toml
docker exec cinder entrypoint.sh config check
docker restart cinder
```

With podman it's the same, just write `podman`. [CUSTOMIZE.md](CUSTOMIZE.md) has examples. Settings in `container/cinder.env` win over that file. `sh container/run.sh config-check` reads the `cinder.toml` in that volume too.

The desktop, avatar, bridge and shell switches are off in a container unless you set them. Putting one in `cinder.toml` works, only a line in `cinder.env` beats it.

## When something's off

**It stops and lists things to fix.** Those come from `cinder.env`. Fix them and run it again.

**She stops right after starting.** The last line in the log says why. Usually the token is wrong, or Message Content and Server Members aren't on at discord.com/developers/applications, your app, Bot.

**"ollama unreachable" in the log.** `OLLAMA_URL` can't be 127.0.0.1, inside the container that's the container. See [Where the models run](#where-the-models-run).

**"container/assets is empty" while building.** Run `sh container/run.sh prepare`. If cinder-ui is somewhere else, point at it with `env CINDER_UI_DIR=/path/to/cinder-ui sh container/run.sh`.

**"permission denied" from Docker.** Run `sudo usermod -aG docker $USER`, log out and back in.

**The container shows as unhealthy.** With `WEB_KEY` set the check asks the dashboard, without it it looks whether she's still running. The log says more.
