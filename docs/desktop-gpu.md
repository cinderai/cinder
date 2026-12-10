# Hardware rendering for her desktop

Nothing here is applied on cinder-host yet. Code is on branch `gpu` of cinder-cs, the script is `scripts/desktop-gpu.sh`.

Goal: her one desktop `:2` (user `cinder`, `cinder.slice`) renders on the Quadro RTX 5000 instead of llvmpipe. Same display number, same cookie `/run/cinder-x/auth2`, same XFCE session, same capture path. No second desktop.

## What changes

`cinder-desktop.service` stops running `Xvfb :2` and runs `Xorg :2` with the nvidia driver instead, headless:

- `/etc/X11/xorg-cinder2.conf`: `Driver nvidia`, `UseDisplayDevice None`, `Virtual 1920 1080`, `AutoAddDevices false` (so the VM's tablet and keyboard never drive her desktop, xdotool works through XTEST), an nvidia `ModulePath` of its own.
- `/etc/systemd/system/cinder-desktop.service.d/gpu.conf`: the Xorg command line, `Restart=on-failure`, `StartLimitIntervalSec=0`, hardening, `DeviceAllow` list.
- `/etc/systemd/system/cinder-session.service.d/gpu.conf`: mesa GL and lavapipe Vulkan env for the XFCE session, and a longer wait for the X server (nvidia Xorg takes a few seconds more than Xvfb).

Why not `/etc/X11/xorg.conf.d/`: the `gpu-xorg` server on `:0` (the owner's desktop, restarted by gpu-watchdog on its own) reads that directory too. A Device/Screen file there would break the owner's desktop at its next restart. So `:2` uses a standalone `-config` and `-configdir /etc/X11/cinder2.conf.d` (empty dir).

Why `UseDisplayDevice None` and not `ConnectedMonitor DFP-0`: `:0` owns DFP-0. The 2026-12-05 test on `:3` failed with "Failed to acquire modesetting permission" with a second `ConnectedMonitor` and worked with `UseDisplayDevice none`. A no-scanout screen has no RandR modes, the fixed 1920x1080 virtual screen is what she gets.

Why root: a non-root Xorg cannot start here (`parse_vt_settings: Cannot open /dev/tty0`, tried 2026-12-06 with `-novtswitch -sharevts vt9` and `-keeptty` as a normal user). The `:3` test on 2026-12-05 and `gpu-xorg` both run Xorg as root. The Xorg unit therefore runs as root inside `cinder.slice` with `NoNewPrivileges`, `ProtectHome`, `ProtectSystem=full`, `IPAddressDeny=any`, `RestrictAddressFamilies=AF_UNIX AF_NETLINK`, and a closed `DevicePolicy`. Her clients still only reach it through the X socket with the cookie. This is the one place where something of hers talks to a root process: an Xorg protocol bug would be a root bug. It is the same exposure `:0` has for the owner. Do not use `--loose` unless the strict device list stops Xorg from starting, `--loose` only drops the `DeviceAllow` lines.

## Who gets which device access

The brief said desktop unit only. That cannot be literal: GLX direct rendering opens `/dev/nvidia*` from the client process, not from the X server. A game under a unit with no device access gets no GPU (NVIDIA indirect GLX is off and GL 1.x only). So:

| unit | /dev/nvidia0, ctl, uvm, modeset | /dev/dri | env |
|---|---|---|---|
| `cinder-desktop` (Xorg, root) | yes, `DeviceAllow` plus `DevicePolicy=closed`, with `/dev/dri/card0`, card1, renderD128, tty, tty0, tty8 | card0, card1, renderD128 | none |
| `cinder-steam`, `cinder-sober`, `cinder-modrinth` (only started for a game lease, see below) | yes | all except `card0` (simple framebuffer) | `__GLX_VENDOR_LIBRARY_NAME=nvidia`, `__EGL_VENDOR_LIBRARY_FILENAMES=...10_nvidia.json`, `VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/nvidia_icd.json` |
| `cinder-session` (XFCE, panel, her launched apps), `run_command` shell units, browser units, everything else in `cinder.slice` | no, unchanged `InaccessiblePaths` wall | no | `__GLX_VENDOR_LIBRARY_NAME=mesa`, mesa EGL, `VK_ICD_FILENAMES=...lvp_icd.json` |

The wall for the blocked units is still `InaccessiblePaths` (mount namespace), exactly as today (`Shell.Gpu`). Nothing loosened: `NoNewPrivileges=yes`, no sudo, same memory slice, same nft table, same polkit. Game units drop only the nvidia and DRI paths from `InaccessiblePaths` (`SandboxHost.GameBlock` still hides `/dev/nvidia-uvm-tools` and `/dev/dri/card0`). They do NOT get `DeviceAllow`/`DevicePolicy`, because a device policy would also cut `/dev/fuse`, `/dev/snd` and input that Steam's pressure-vessel and flatpak's bwrap use.

The `mesa` vendor env is what keeps the blocked units sane: the X server now advertises NVIDIA GLX, and a client without device access would otherwise try the nvidia vendor library and find no GL. `__GLX_VENDOR_LIBRARY_NAME=mesa glxinfo` against an nvidia X server was checked on `:0` (2026-12-06) and renders on llvmpipe. Do not set `__NV_PRIME_RENDER_OFFLOAD`: the X screen is already nvidia. One `nvidia_icd.json` covers 32-bit Proton too (its `library_path` has no directory and `libnvidia-gl-580:i386` is installed).

Flatpak (Sober, Modrinth) does not inherit host env or host GL. They need the nvidia GL runtime matching the driver, installed for her user on the big disk, not system-wide (root disk is 94% full):

```
sudo -u cinder env HOME=/srv/cinder/home/cinder FLATPAK_USER_DIR=/srv/cinder/home/cinder/.local/share/flatpak flatpak --user remote-add --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo
sudo -u cinder env HOME=/srv/cinder/home/cinder FLATPAK_USER_DIR=/srv/cinder/home/cinder/.local/share/flatpak flatpak --user install -y flathub org.freedesktop.Platform.GL.nvidia-580-196-07
```
Check with `flatpak --user search nvidia-580` first, and pick the branch that matches the app runtime. Untested, Steam on the host does not need this. Pressure-vessel and bwrap under `NoNewPrivileges` may still fail, see `LAUNCHER_ALLOW_NEW_PRIVS` in steam.md.

## The GPU lease (C#)

`GpuManager.Lease("game", 5000, unload)` and `GameLease` (`src/Cinder.Core/Steam/GameLease.cs`). Rules, all covered by `tests/Cinder.Tests/GameGpuTests.cs`:

- Taking the slot refuses when: training holds the GPU (`Held`), the maintenance flag exists, a model is loading, or the numbers do not fit (`UsedMb + 5000 > budget - headroom`).
- On a successful take it unloads `image`, `whisper` and `vision` if they are resident. The chat LLM stays. They reload on demand if they fit (whisper and tts do, vision does for a game session).
- While the slot is held the slot counts in `UsedMb` and `Ensure` throws instead of overcommitting. That means picture jobs fail with "a game on her desktop has 5000 MB of the gpu, image has to wait" until the game is closed. Chat and voice keep working.
- Release is tied to the game, not to the play session: the 20 s Steam tick gives the slot back when no Steam game and no Roblox/Minecraft is running and at least 240 s passed since the take (launch grace). Also released on a failed launch, `/cinderplay steam stop`/`kill`/`off` and `launcher_stop`. If only the session loop ends the game keeps running and keeps its slot (it still holds VRAM). If you would rather end the game with the session, say so.
- The Steam client unit gets the GPU only while a game is leased. If the client was already running without it, launch shuts it down and starts it with the GPU (about 30 s, no re-login, the refresh token is on disk). When the slot is given back the client is shut down again so no idle unit keeps the device paths. Install and login windows never get the GPU.
- Training: the dashboard retrain refuses (`Preflight` problem) while a game is running or the slot is held. I checked the brief's claim and it was wrong: nothing stopped games when training starts. Setting the maintenance flag only ends the play session loop; the game process stayed alive. Now it refuses before the retrain renames her. The command line path (`cinder train`, the old timer) is a separate process and cannot see the lease; it relies on `GpuIdle` (under 10% util and under 6000 MB used) which a running game fails, except with `--force`.

## Steps for the owner (after training has finished)

Check first, needs nothing and changes nothing:
```
scp ./scripts/desktop-gpu.sh user@cinder-host:/tmp/
ssh user@cinder-host 'bash /tmp/desktop-gpu.sh --check'
```
It lists BUSY reasons. The apply refuses while any is true (training process, `/srv/cinder/maintenance`, a game, Ollama with no model loaded).

Order matters. On 2026-12-05 the first `:3` Xorg started while Ollama was loading and Ollama's llama-server GPU discovery timed out (cold load 100 s, chat and voice died). So:
1. Training finished, maintenance flag gone, `Cinder [Training]` name restored.
2. Her chat model is loaded and idle (`curl -s 127.0.0.1:11434/api/ps` shows it; send her one message if not). Nobody in her voice channel.
3. `ssh -t user@cinder-host 'sudo bash /tmp/desktop-gpu.sh --apply'`. It stops her desktop (apps she had open die), starts Xorg on `:2`, waits for it, starts the session, runs the test list below and rolls back by itself if `:2` does not come up or a test fails. Backup first in `/srv/cinder/backup/desktop-gpu-<date>/` (manifest, copies of both unit files, nft file, x-auth helper, pre-state).
4. `ssh user@cinder-host 'bash /tmp/desktop-gpu.sh --check'` again, and look at her desktop in `Show her screen` on the dashboard or the Activity view.
5. Do NOT deploy or restart anything else. The bot needs no restart: it finds `:2` again by itself. The C# game lease needs a normal deploy of branch `gpu` (build, rsync, `systemctl restart cinder-cs` while she is not in voice) and `steam on`.

Rollback at any time (restores Xvfb exactly, removes the three files, the X lock and socket that a root Xorg leaves behind and that Xvfb as `cinder` could not delete):
```
ssh -t user@cinder-host 'sudo bash /tmp/desktop-gpu.sh --rollback'
```
If the strict device list is the problem: `sudo bash /tmp/desktop-gpu.sh --apply --loose` (the first failed attempt already rolled back).

## Verification (what `--apply` and `--check` run as her)

All through `systemd-run` with her real confinement (`User=cinder`, `NoNewPrivileges`, same wall), once as a game unit and once as a blocked unit:

- `xdpyinfo`: `NV-GLX`, 1920x1080, Composite, DAMAGE, XFIXES, XTEST, MIT-SHM, RANDR.
- Game unit: `glxinfo -B` shows `Quadro RTX 5000` and `direct rendering: Yes`; `vulkaninfo --summary` shows `driverName = NVIDIA`; `glxgears` prints an FPS line (the `:3` test reached about 15,700 FPS).
- Blocked unit: `glxinfo -B` shows `llvmpipe`, `/dev/nvidia0` cannot be opened, `vulkaninfo` shows no NVIDIA device.
- Capture as her: `ffmpeg -f x11grab`, `xwd -root`, and `xdotool mousemove 100 100` (XTEST). The bot's captures run as the owner with the ACL on the cookie; `xdpyinfo` with the owner's own `~/.Xauthority` is checked too.
- Later, a tiny Proton game and a Sober/Modrinth start: `vkcube` as a game unit (`systemd-run` with the same props) first.

Checked read-only on cinder-host on 2026-12-06, nothing started or changed: driver 580.196.07 open, `xserver-xorg-video-nvidia-580`, `libnvidia-gl-580` amd64 and i386, `mesa-utils`, `vulkan-tools`, `xdotool`, `ffmpeg` installed; `nvidia_drv.so` and `libglxserver_nvidia.so` present; on `:0` (the owner's nvidia Xorg) `glxinfo -B` = Quadro RTX 5000 NVIDIA 4.6, with `__GLX_VENDOR_LIBRARY_NAME=mesa` = llvmpipe, `vulkaninfo` lists the Quadro (nvidia ICD) and llvmpipe, `ffmpeg -f x11grab` works on it, and Composite, DAMAGE, DRI3, Present, XTEST, MIT-SHM, RANDR are present. `import` (ImageMagick) is not installed, use `ffmpeg` or `xwd` (the bot uses ffmpeg). `--check` ran clean against the live box. A normal-user Xorg start failed on the tty as above and was removed. Not tested: the root Xorg on `:2` itself (training was using the GPU), `DevicePolicy=closed` with that list, the Xorg hardening set, and games.

## Risks

- A crash of the nvidia Xorg takes her whole desktop down with it (`cinder-session` is `BindsTo` it). The unit has `Restart=on-failure`, `RestartSec=5`, no start limit, and the session starts again with it. Her open apps, a running game and the Steam client are lost. The bot's desktop tools fail until `:2` is back (xdotool, capture, the game session loop ends with an error), then work again without a restart. The `cinder-steam` unit loses its display and exits; the 20 s tick then sees no game and releases the slot.
- Every restart of the nvidia Xorg touches the GPU. Never restart `cinder-desktop` while Ollama is loading a model, in training, or while someone is in voice (the 2026-12-05 starve).
- A game can use up to the whole card. The slot is a budget on the bot side only, nothing in the driver caps it. GPU memory pressure slows or evicts her chat model (it is resident but Ollama can be starved), and a game in a tight loop competes for compute with her LLM and voice. 5 GB is enough for light games, not for modern ones.
- Her game processes and the game units can now see the whole GPU process list with `nvidia-smi` (process names and sizes, not other users' memory contents) and can open the device files. Blocked units cannot.
- `Xorg` as root with a client-facing socket (see Why root). The cookie file stays `root:cinder 640` plus the ACL for the owner.
- Two nvidia Xorg servers on one card (`:0` and `:2`) worked on 2026-12-05 for the 10 minutes the `:3` test ran, no longer. Long-term behaviour next to selkies is unproven.
- The nvidia `UseDisplayDevice None` screen reserves 24 GB of virtual address space ("indirect memory") in the Xorg process; not RSS, but it counts toward address space limits if any are set.
- Hardware cursor is off on a no-scanout screen (software cursor). Screenshots and the Activity view draw the pointer themselves, so no change expected.
- Steam account risks and the anti-cheat notes in steam.md and launchers.md are unchanged.
