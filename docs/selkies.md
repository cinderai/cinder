# Smooth view of her desktop (Selkies)

Nothing here is installed on cinder-host yet. Code is on branch `sel` of cinder-cs, install script `scripts/selkies-her-desktop.sh`, page in the Python repo `ui/screen.*`.

## What it is

Her confined desktop `:2` (Xorg nvidia now, Xvfb if rolled back) gets a second Selkies instance, `cinder-selkies.service`. It exists only while a Take control session runs. The old 3 fps JPEG overlay stays as the fallback ("Basic view").

```
browser -> reverse proxy Caddy (/cinder*, owner-only auth, adds X-Cinder-Key) -> bot :8097
        -> ScreenProxy (C#, owner + key + control active) -> 127.0.0.1:8083 selkies -> :2
```

No Caddy change. `/cinder*` already goes to the bot with owner auth, and Caddy's `reverse_proxy` upgrades websockets by itself.

## How media reaches the browser

This Selkies build (0.0.0-dev, pixelflux) defaults to `--mode websockets`: H.264 access units go over one WebSocket and the browser decodes them with WebCodecs. cinder-host's own desktop (`desktop.example.net/selkies/`) already works that way through Caddy and the Cloudflare tunnel, with no TURN and no UDP port. The unit pins `--mode websockets --enable-dual-mode false`, so WebRTC can never be picked. Nothing needs a UDP rule.

The bot's Kestrel has a raw hook in front of the router (`Kestrel.Start(..., raw:)`, `ScreenProxy.Handle`) for `<base>/screen/s/*` (so `/cinder/screen/s/`). It does the checks the router would have done, because it bypasses `Guard` and `OwnerGate`:

1. `X-Cinder-Key` digest equals the dashboard key, else 401.
2. `Remote-User` is the owner (same owner check as the dashboard), else 403.
3. `RemoteControl.IsActive`, else 409.
4. The stream is up, else 503.
5. GET and HEAD only. `/api/*` is refused except `/api/websockets` and `/api/turn` (file, upload, print and apps endpoints never reach selkies).
6. WebSocket: the browser `Origin` host must equal the `Host` header (cross-site refused), max 3 viewers, the proxy then sets `Origin: http://127.0.0.1:8083` itself so selkies' same-origin guard passes. Subprotocols pass through.

`GET /` is rewritten to add `<style id="cs-hide">` (hides Selkies' `.toggle-handle` and `.stream-strip`) and goes out with `Accept-Encoding: identity` upstream. Selkies' own `frame-ancestors 'self'` stays, the dashboard's `DENY` headers are not applied to the proxied client (they would blank it).

## The wrapper page

`<base>/screen` (owner only, served by `Dash.ScreenPage`, files `ui/screen.html|css|js`): slim top bar with Back, session time left, Selkies, Fullscreen, +15 min, Basic view, End control, then an iframe filling the rest of the window (`100dvh`, wraps on phones). It opens only when `/api/control` says active and `screen.up`; otherwise it says why and goes to the basic view (`/cinder/?basic=1`). It polls every 5 s and shows "Control isn't running" when the session ends.

The Selkies button toggles the menu. The wrapper owns the iframe (same origin), so it disables the `cs-hide` style and taps Selkies' own sidebar handle with pointer events to open the drawer, and the reverse to close it. Closing the drawer by hand turns the button off too.

The dashboard's Take control now opens the wrapper when the stream is up and the old overlay otherwise. The overlay bar got a "Smooth view" button.

## Control lifecycle (C#, `ScreenStream` + `RemoteControl`)

- Start: `RemoteControl.Start` runs `sudo -n systemctl start cinder-selkies.service`, polls `http://127.0.0.1:8083/` for up to 20 s. If the unit is missing, fails or does not answer, it is stopped again, `Problem` says why, and control still starts (basic view only).
- End, expire, kill: stream unit stopped and every proxied socket cancelled first, then the held keys and buttons are released, then the audit line.
- Tick (the 5 s sampler): a stream that is up while control is not active is stopped.
- Bot start: stops the unit unless control is active (control state is in memory).
- `POST /api/control/selkies {"on": false}` switches the smooth view off (state `selkies_on`), then control always uses the basic view.
- `GET /api/control` and the start reply carry `screen: {enabled, up, problem}`.
- Env: `SELKIES_PORT` (8083), `SELKIES_UNIT` (cinder-selkies.service).
- While control is on, her tools pause, the Activity screen is blanked, limits (default 30 min, max 2 h, +15) and the kill switch are the existing `RemoteControl` rules. Nothing about them changed.

## The unit and the install script

`scripts/selkies-her-desktop.sh --check | --apply [--smoke] [--loose] | --rollback [--from DIR]`. Idempotent. `--apply` backs up to `/srv/cinder/backup/selkies-<date>/` (manifest of had/none), writes four small files, validates the sudoers file with `visudo -cf` and the runner with `bash -n`, `systemd-analyze verify`, `daemon-reload`. It never starts the stream and never touches `cinder-desktop`, `cinder-session`, X or the GPU units. `--smoke` starts the unit once with no browser connected (selkies captures only after a client joins), checks the port answers and is loopback only, and stops it.

Files:

| file | what |
|---|---|
| `/etc/systemd/system/cinder-selkies.service` | `User=ned` (the bot's user, the cookie ACL already names the owner), `DISPLAY=:2`, `XAUTHORITY=/run/cinder-x/auth2`, own `RuntimeDirectory=/run/cinder-selkies` as HOME and XDG_RUNTIME_DIR (no sharing of the owner's cups, pulse or uinput sockets with the `:0` selkies), `After=` + `Requisite=cinder-desktop.service` (starting it can never start her desktop), no `[Install]`, never enabled, `NoNewPrivileges`, `ProtectSystem=full`, `ProtectHome`, empty capability set, `IPAddressDeny=any` + `IPAddressAllow=localhost`, no `PrivateTmp` (needs `/tmp/.X11-unix`), `MemoryMax=1800M`, `OOMScoreAdjust=300` (it dies before Ollama or whisper) |
| `.../cinder-selkies.service.d/devices.conf` | `DevicePolicy=closed` + nvidia0, nvidiactl, nvidia-uvm, nvidia-modeset, dri/renderD128 only. `--loose` leaves it out |
| `/usr/local/bin/cinder-selkies-run` | picks the encoder args at start time (see below) |
| `/etc/sudoers.d/cinder-selkies` | `ned ALL=(root) NOPASSWD: /usr/bin/systemctl start cinder-selkies.service, /usr/bin/systemctl stop cinder-selkies.service` |

The owner already has `NOPASSWD: ALL` on the bot host, so starting works today even without the file. The rule is the narrow one to keep if that is ever tightened. The bot unit has no `NoNewPrivileges`, so `sudo` works from it.

Selkies flags (all checked against `selkies --help` on the box): `--addr 127.0.0.1 --port 8083`, websockets mode, no basic auth (the proxy and the loopback bind are the gate, her uid is rejected from local tcp ports below 32768 by `/etc/cinder-net.nft`), resize locked to 1920x1080 (no RandR modes on the nvidia `:2`, selkies must not resize her screen), audio, microphone, gamepad, webcam, sharing, file transfers, printing and the command channel off, clipboard on, apps/sharing/files/gamepads/audio panels hidden. No `--wm` or `--desktop`, which would take the window-manager selection from her xfwm4.

Encoder, picked automatically by `cinder-selkies-run`: nvidia Xorg on `:2` and `/dev/nvidia0` present means `gpu`, h264enc on NVENC (selkies encodes in place with NvFBC capture, the same path the `:0` instance logs as `Mode: H264 (NVENC)`), 60 fps cap, 12 Mbit/s CBR with congestion control (1-30 Mbit/s range), Turbo mode (every frame encoded). Otherwise `software`: x264 (selkies' own low-latency setting), `--use-cpu true`, 30 fps cap, 5 Mbit/s. Per-box overrides: `/etc/default/cinder-selkies` with `CINDER_SELKIES_EXTRA="--framerate 45,8-60"` etc. Selkies picks the actual encoder when a browser joins; on a GPU box check `journalctl -u cinder-selkies | grep Mode:` for `H264 (NVENC)`. If it says x264 on the nvidia desktop, try `--loose`.

## Expectations

- Latency: LAN or tunnel is one hop of H.264 over TCP, so expect probably 60 to 150 ms glass to glass on the nvidia desktop (an estimate, not measured), a little more through the Cloudflare tunnel. A stall on the TCP path shows as a freeze and then a catch-up, congestion control cuts the bitrate then.
- Frame rate: up to 60 fps on NVENC, the picture only moves as fast as her desktop does. Software mode is capped at 30 fps and will take 2 to 3 cores of the 6 while she is also running whisper.
- Not on the box: the old JPEG view is about 3 fps.

## Things to know

- Input from Selkies goes straight to X (XTEST). It does not go through `ControlMap`, so the blocks there (Super key, ctrl+alt with BackSpace, Delete or F keys) do not apply in the smooth view. The old overlay keeps them. `DontVTSwitch` and X's zap setting cover the worst.
- The bot's event counters (`Events`, `Typed`) do not count smooth-view input.
- The viewer is owner only, but anything typed goes to her desktop, including to Steam login windows.
- NVENC and NvFBC VRAM (a few hundred MB) is not counted in `GpuManager`.
- A second NvFBC session beside the `:0` one is untested.
- If the nvidia `:2` is restarted while a stream is up, selkies exits and `Restart=on-failure` brings it back, the browser has to reload.

## Not tested

Not run at all on the box: starting the unit, a real browser session, NVENC/NvFBC on `:2`, resolution lock, clipboard, keyboard and mouse through selkies, mobile layout, fullscreen, the Selkies button (synthetic pointer events on `.toggle-handle`, selectors read from the served client build of 2026-11-23), the CSS hide, auto-fit of the canvas. Tested here with fakes and a fake selkies upstream (real Kestrel, real websockets): auth refusals, path rules, HTML rewrite, text and 60 KB binary frames both ways, origin check, viewer cap, socket drop on End, start/stop commands and order, failure fallback, wrapper route, switch route. `--check` was run on the box (read only) and passed; the unit, sudoers and runner text were validated there with `systemd-analyze verify`, `visudo -cf` and a flag-by-flag check against `selkies --help`.

## Apply (the owner)

```
scp ./scripts/selkies-her-desktop.sh user@cinder-host:/tmp/
ssh user@cinder-host 'sudo bash /tmp/selkies-her-desktop.sh --apply --smoke && sudo bash /tmp/selkies-her-desktop.sh --check'
```
Then deploy the bot (build, rsync, restart while she is not in voice) and sync the Python repo `ui/` (screen.html, screen.css, screen.js, app.js, page.html) to `/srv/cinder/cs/ui`. Rollback: `sudo bash /tmp/selkies-her-desktop.sh --rollback`. The bot without the unit still works: control falls back to the basic view.
