# Hardware rendering for her desktop

The script is `scripts/desktop-gpu.sh`.

The goal is for her one desktop `:2` (user `cinder`, `cinder.slice`) to render on the Quadro RTX 5000 and not llvmpipe. Same display number, same cookie `/run/cinder-x/auth2`, same XFCE session, same capture path, no second desktop.

## What changes

`cinder-desktop.service` stops running `Xvfb :2` and runs a headless `Xorg :2` with the nvidia driver:

- `/etc/X11/xorg-cinder2.conf`: `Driver nvidia`, `UseDisplayDevice None`, `Virtual 1920 1080`, `AutoAddDevices false` (so the VM's tablet and keyboard never drive her desktop, xdotool works through XTEST), and its own nvidia `ModulePath`.
- `/etc/systemd/system/cinder-desktop.service.d/gpu.conf`: the Xorg command line, `Restart=on-failure`, `StartLimitIntervalSec=0`, hardening, `DeviceAllow` list.
- `/etc/systemd/system/cinder-session.service.d/gpu.conf`: mesa GL and lavapipe Vulkan env for the XFCE session, and a longer wait for the X server (nvidia Xorg takes a few seconds longer than Xvfb).

It can't go in `/etc/X11/xorg.conf.d/`, because the `gpu-xorg` server on `:0` (your desktop, restarted by gpu-watchdog by itself) reads that directory too. A Device/Screen file there would break your desktop at its next restart. So `:2` uses a standalone `-config` and `-configdir /etc/X11/cinder2.conf.d` (empty dir).

It's `UseDisplayDevice None` and not `ConnectedMonitor DFP-0` since `:0` owns DFP-0. A test on `:3` on 2026-12-05 failed with "Failed to acquire modesetting permission" with a second `ConnectedMonitor` and worked with `UseDisplayDevice none`. A no-scanout screen has no RandR modes, so she gets the fixed 1920x1080 virtual screen.

Xorg has to run as root. A non-root one can't start here (`parse_vt_settings: Cannot open /dev/tty0`, tried 2026-12-06 with `-novtswitch -sharevts vt9` and `-keeptty` as a normal user), and both the `:3` test on 2026-12-05 and `gpu-xorg` run it as root. So the unit runs as root inside `cinder.slice` with `NoNewPrivileges`, `ProtectHome`, `ProtectSystem=full`, `IPAddressDeny=any`, `RestrictAddressFamilies=AF_UNIX AF_NETLINK`, and a closed `DevicePolicy`. Her clients still only reach it through the X socket with the cookie. It's the one place where something of hers talks to a root process, so an Xorg protocol bug would be a root bug (`:0` has the same exposure for you). Don't use `--loose` unless the strict device list stops Xorg from starting. All it does is drop the `DeviceAllow` lines.

## Who gets which device access

Giving only the desktop unit access doesn't work. GLX direct rendering opens `/dev/nvidia*` from the client process, not the X server, so a game under a unit with no device access gets no GPU (NVIDIA indirect GLX is off and only does GL 1.x). So:

| unit | /dev/nvidia0, ctl, uvm, modeset | /dev/dri | env |
|---|---|---|---|
| `cinder-desktop` (Xorg, root) | yes, `DeviceAllow` plus `DevicePolicy=closed`, with `/dev/dri/card0`, card1, renderD128, tty, tty0, tty8 | card0, card1, renderD128 | none |
| `cinder-steam`, `cinder-sober`, `cinder-modrinth` (only started for a game lease, see below) | yes | all except `card0` (simple framebuffer) | `__GLX_VENDOR_LIBRARY_NAME=nvidia`, `__EGL_VENDOR_LIBRARY_FILENAMES=...10_nvidia.json`, `VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/nvidia_icd.json` |
| `cinder-session` (XFCE, panel, her launched apps), `run_command` shell units, browser units, everything else in `cinder.slice` | no, unchanged `InaccessiblePaths` wall | no | `__GLX_VENDOR_LIBRARY_NAME=mesa`, mesa EGL, `VK_ICD_FILENAMES=...lvp_icd.json` |

The blocked units are still walled off with `InaccessiblePaths` (mount namespace), same as before (`Shell.Gpu`). Unchanged: `NoNewPrivileges=yes`, no sudo, same memory slice, same nft table, same polkit. Game units only drop the nvidia and DRI paths from `InaccessiblePaths` (`SandboxHost.GameBlock` still hides `/dev/nvidia-uvm-tools` and `/dev/dri/card0`). They do NOT get `DeviceAllow`/`DevicePolicy`, because a device policy would also cut off `/dev/fuse`, `/dev/snd` and input, which Steam's pressure-vessel and flatpak's bwrap use.

The `mesa` vendor env is what keeps the blocked units working. The X server now advertises NVIDIA GLX, and a client without device access would try the nvidia vendor library and find no GL. `__GLX_VENDOR_LIBRARY_NAME=mesa glxinfo` against an nvidia X server was checked on `:0` (2026-12-06) and renders on llvmpipe. Don't set `__NV_PRIME_RENDER_OFFLOAD`, the X screen is already nvidia. One `nvidia_icd.json` covers 32-bit Proton too (its `library_path` has no directory and `libnvidia-gl-580:i386` is installed).

Flatpak (Sober, Modrinth) doesn't inherit host env or host GL. They need the nvidia GL runtime that matches the driver, installed for her user on the big disk and not system-wide (root disk is 94% full):

```
sudo -u cinder env HOME=/srv/cinder/home/cinder FLATPAK_USER_DIR=/srv/cinder/home/cinder/.local/share/flatpak flatpak --user remote-add --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo
sudo -u cinder env HOME=/srv/cinder/home/cinder FLATPAK_USER_DIR=/srv/cinder/home/cinder/.local/share/flatpak flatpak --user install -y flathub org.freedesktop.Platform.GL.nvidia-580-196-07
```
Check with `flatpak --user search nvidia-580` first and pick the branch that matches the app runtime. Untested, and Steam on the host doesn't need it. Proton's pressure-vessel under `NoNewPrivileges` may still fail, see `LAUNCHER_ALLOW_NEW_PRIVS` in steam.md.

## The GPU lease (C#)

`GpuManager.Lease("game", 5000, unload)` and `GameLease` (`src/Cinder.Core/Steam/GameLease.cs`). `tests/Cinder.Tests/GameGpuTests.cs` covers all these rules:

- Taking the slot is refused when training holds the GPU (`Held`), the maintenance flag exists, a model is loading, or the numbers don't fit (`UsedMb + 5000 > budget - headroom`).
- A successful take unloads `image`, `whisper` and `vision` if they're resident. The chat LLM stays. They reload on demand if they fit (whisper and tts do, vision does for a game session).
- While the slot is held it counts in `UsedMb` and `Ensure` throws instead of overcommitting. So picture jobs fail with "a game on her desktop has 5000 MB of the gpu, image has to wait" until the game is closed. Chat and voice keep working.
- The slot is tied to the game, not the play session. The 20 s Steam tick gives it back when no Steam game and no Roblox/Minecraft is running and at least 240 s passed since the take (launch grace). It's also released on a failed launch, `/cinderplay steam stop`/`kill`/`off` and `launcher_stop`. If only the session loop ends, the game keeps running and keeps its slot (it still holds VRAM).
- The Steam client unit only gets the GPU while a game is leased. If the client was already running without it, launch shuts it down and starts it with the GPU (about 30 s, no re-login, the refresh token is on disk). When the slot is given back the client is shut down again so no idle unit keeps the device paths. Install and login windows never get the GPU.
- The dashboard retrain refuses (`Preflight` problem) while a game is running or the slot is held, before the retrain renames her. This matters because setting the maintenance flag only ends the play session loop and leaves the game process alive. The command line path (`cinder train`, the old timer) is a separate process and can't see the lease. It relies on `GpuIdle` (under 10% util and under 6000 MB used), which a running game fails, except with `--force`.

## Steps for the owner (after training has finished)

Check first. It needs nothing and changes nothing:
```
scp ./scripts/desktop-gpu.sh user@cinder-host:/tmp/
ssh user@cinder-host 'bash /tmp/desktop-gpu.sh --check'
```
It lists BUSY reasons, and the apply refuses while any of them is true (training process, `/srv/cinder/maintenance`, a game, Ollama with no model loaded).

Order matters. On 2026-12-05 the first `:3` Xorg started while Ollama was loading, Ollama's llama-server GPU discovery timed out (cold load 100 s) and chat and voice died. So:
1. Training is finished, the maintenance flag is gone and the `Cinder [Training]` name is restored.
2. Her chat model is loaded and idle (`curl -s 127.0.0.1:11434/api/ps` shows it, send her one message if not). Nobody in her voice channel.
3. `ssh -t user@cinder-host 'sudo bash /tmp/desktop-gpu.sh --apply'`. It stops her desktop (apps she had open die), starts Xorg on `:2`, waits for it, starts the session, runs the tests below, and rolls back by itself if `:2` doesn't come up or a test fails. It backs up first to `/srv/cinder/backup/desktop-gpu-<date>/` (manifest, copies of both unit files, nft file, x-auth helper, pre-state).
4. `ssh user@cinder-host 'bash /tmp/desktop-gpu.sh --check'` again, and look at her desktop in `Show her screen` on the dashboard or the Activity view.
5. Do NOT deploy or restart anything else. The bot doesn't need a restart, it finds `:2` again by itself. The C# game lease needs a normal deploy (build, rsync, `systemctl restart cinder-cs` while she isn't in voice) and `steam on`.

You can roll back at any time. It restores Xvfb exactly, removes the three files, and removes the X lock and socket that a root Xorg leaves behind (Xvfb as `cinder` couldn't delete those):
```
ssh -t user@cinder-host 'sudo bash /tmp/desktop-gpu.sh --rollback'
```
If the strict device list is the problem, run `sudo bash /tmp/desktop-gpu.sh --apply --loose` (the failed first attempt already rolled back).

## Verification (what `--apply` and `--check` run as her)

It all goes through `systemd-run` with her real confinement (`User=cinder`, `NoNewPrivileges`, same wall), once as a game unit and once as a blocked unit:

- `xdpyinfo`: `NV-GLX`, 1920x1080, Composite, DAMAGE, XFIXES, XTEST, MIT-SHM, RANDR.
- Game unit: `glxinfo -B` shows `Quadro RTX 5000` and `direct rendering: Yes`; `vulkaninfo --summary` shows `driverName = NVIDIA`; `glxgears` prints an FPS line (the `:3` test reached about 15,700 FPS).
- Blocked unit: `glxinfo -B` shows `llvmpipe`, `/dev/nvidia0` cannot be opened, `vulkaninfo` shows no NVIDIA device.
- Capture as her: `ffmpeg -f x11grab`, `xwd -root`, and `xdotool mousemove 100 100` (XTEST). The bot's captures run as the owner with the ACL on the cookie; `xdpyinfo` with the owner's own `~/.Xauthority` is checked too.
- Later, a tiny Proton game and a Sober/Modrinth start: `vkcube` as a game unit (`systemd-run` with the same props) first.

Checked read-only on cinder-host on 2026-12-06, nothing started or changed: driver 580.196.07 open, `xserver-xorg-video-nvidia-580`, `libnvidia-gl-580` amd64 and i386, `mesa-utils`, `vulkan-tools`, `xdotool`, `ffmpeg` installed, and `nvidia_drv.so` and `libglxserver_nvidia.so` present. On `:0` (your nvidia Xorg) `glxinfo -B` = Quadro RTX 5000 NVIDIA 4.6, with `__GLX_VENDOR_LIBRARY_NAME=mesa` = llvmpipe, `vulkaninfo` lists the Quadro (nvidia ICD) and llvmpipe, `ffmpeg -f x11grab` works on it, and Composite, DAMAGE, DRI3, Present, XTEST, MIT-SHM, RANDR are there. `import` (ImageMagick) isn't installed, use `ffmpeg` or `xwd` (the bot uses ffmpeg). `--check` ran clean against the live box. A normal-user Xorg start failed on the tty as above and was removed. Not tested: the root Xorg on `:2` itself (training was using the GPU), `DevicePolicy=closed` with that list, the Xorg hardening set, and games.

## Risks

- If the nvidia Xorg crashes it takes her whole desktop with it (`cinder-session` is `BindsTo` it). The unit has `Restart=on-failure`, `RestartSec=5`, no start limit, and the session comes back with it, but her open apps, a running game and the Steam client are lost. The bot's desktop tools fail until `:2` is back (xdotool, capture, the game session loop ends with an error), then work again without a restart. The `cinder-steam` unit loses its display and exits, then the 20 s tick sees no game and releases the slot.
- Every restart of the nvidia Xorg touches the GPU. Never restart `cinder-desktop` while Ollama is loading a model, in training, or while someone is in voice (the 2026-12-05 starve).
- A game can use the whole card. The slot is only a budget on the bot side, nothing in the driver caps it. GPU memory pressure slows or evicts her chat model (it's resident but Ollama can be starved), and a game in a tight loop fights her LLM and voice for compute. 5 GB is enough for light games, not modern ones.
- Her game processes and the game units can now see the whole GPU process list with `nvidia-smi` (process names and sizes, not other users' memory contents) and can open the device files. Blocked units can't.
- `Xorg` runs as root with a client-facing socket (see above). The cookie file stays `root:cinder 640` plus the ACL for you.
- Two nvidia Xorg servers on one card (`:0` and `:2`) worked on 2026-12-05 for the 10 minutes the `:3` test ran, no longer than that. Nobody knows how it behaves long term next to selkies.
- The nvidia `UseDisplayDevice None` screen reserves 24 GB of virtual address space ("indirect memory") in the Xorg process. It's not RSS, but it counts toward address space limits if any are set.
- A no-scanout screen has the hardware cursor off (software cursor). Screenshots and the Activity view draw the pointer themselves so nothing should change.
- The Steam account risks and anti-cheat notes in steam.md and launchers.md still apply.
