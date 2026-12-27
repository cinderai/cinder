# Steam on her desktop

## What it does

Her confined desktop `:2` (Xvfb, user `cinder`, `cinder.slice`) can run Steam. She gets these tools: `steam_status`, `steam_search`, `steam_install`, `steam_launch`, `steam_stop`, `steam_uninstall`, `game_session`. Everything except status, search and stop is owner-only unless `others_launch` is on in `data/steam_policy.json`.

You control it with `/cinderplay steam <action>` (status, on, off, install, launch, stop, uninstall, session, allow, deny, unlist, adult, multiplayer, others, policy, kill, login) and the Games card on the dashboard Voice tab (`/api/steam*`, CSRF, audited by route name only). It's a separate slash command because `/cinder` is at Discord's 25 subcommand limit.

Steam is OFF until you turn it on (`/cinderplay steam on`).

## Where things live (nothing big on the root disk)

- Steam client: `/srv/cinder/home/cinder/.steam/debian-installation` (her home is a 120 GB loop image on `/srv/cinder`, not the root disk).
- Library: `/srv/cinder/steam-lib/steamapps` on the 885 GB disk. `steam-setup.sh` symlinks `steamapps` in the Steam root to it, so the client and steamcmd share one library, Proton prefixes (`compatdata`) and shader caches included.
- steamcmd: `/srv/cinder/home/cinder/steamcmd`. Optional, only used when `install_via` is `steamcmd`.
- Proton GE: `compatibilitytools.d` in the Steam root.
- Setup script temp and caches: `/srv/cinder/home/cinder/.cache/steam-dl` (`/srv/cinder/tmp` is not writable by cinder).
- Policy: `data/steam_policy.json` next to the bot database (`/srv/cinder/app/data/`).

## What is already on cinder-host (checked 2026-12-06)

steam-installer, steam-libs (amd64 and i386), libc6:i386, libgl1:i386, libnvidia-gl-580:i386, libvulkan1:i386, mesa-vulkan-drivers:i386, wmctrl, xdotool, xvfb, and flatpak 1.14.6 with Sober 1.8.0 and Modrinth App 0.23.1 installed system-wide. The Steam client was already bootstrapped on 2026-12-05. So there's nothing to apt install and the root disk impact is 0.

## Steps for the owner

1. Run the setup as her user (it logs to `/srv/cinder/home/cinder/steam-setup.log`):
   `ssh user@cinder-host 'sudo -u cinder env HOME=/srv/cinder/home/cinder /srv/cinder/app/scripts/steam-setup.sh --dry'` and then again without `--dry`. Copy `scripts/steam-setup.sh` to cinder-host first. Exit code 2 means it printed sudo commands for you.
2. Sudo commands to approve (root disk impact in brackets):
   - `sudo install -d -o cinder -g cinder -m 755 /srv/cinder/steam-lib` [0, lives on /srv/cinder]
   - Nothing else. Ubuntu already ships AppArmor profiles for `steam` and `flatpak` that allow user namespaces. Her units run with NoNewPrivileges though, which can stop those profiles from applying to Proton's pressure-vessel or Flatpak's bwrap. Proton is untested on the box (Sober and Modrinth started fine, see docs/launchers.md). If games fail with bwrap errors, set `LAUNCHER_ALLOW_NEW_PRIVS=1` in `/srv/cinder/cs/cinder-cs.env`. That drops NoNewPrivileges for the Steam, Sober and Modrinth units only (she still has no sudo).
3. Make her a free Steam account with no payment method and no purchases ever. Do NOT add a card or Steam Wallet funds. Turn on Steam Guard.
4. Deploy the bot, then `/cinderplay steam on`.
5. Log in once, see below. The quickest way for any login is the live remote control in docs/launchers.md (Take control).
6. If you want to play together, add friends from your own account, and set her friend requests and chat to friends only in the account's privacy settings. She has no tool to add friends or chat in Steam.
7. Tell her `steam_search`, or give her appids. Everything is free-only.

## Login (design)

The password never goes through her LLM, the database, the command line, logs or Discord.

1. Pick `steam` on the dashboard Games card and press "Open the login window". The bot starts the Steam client in its own unit and arms the login guard. While it's armed, or a window titled like "Sign in to Steam" or "Steam Guard" exists, `desktop_look`, `desktop_click_text`, `desktop_type`, `desktop_key`, `screenshot`, `screen_clip`, the game session loop and the Activity screen stage all refuse or blank her screen.
2. Type username, password and the Steam Guard code if you have one into the masked fields and press "Sign in to Steam". `POST /api/steam/login` types them into her login window with `xdotool type --file -`, so the secret only goes over stdin, never argv. The password is cleared from the browser field right away. Audit rows only store the route name.
3. If Steam asks for a Guard code or phone approval, approve it on your phone or type the code with the "type into her screen" box (also stdin only), then Done. "Show her screen" gets a PNG of her desktop for you only (owner key).
4. The refresh token stays inside Steam's own files (`config/loginusers.vdf`, `ssfn`, config.vdf). The only things read from them are the account name and the active user id from `registry.vdf`.
5. The guard releases on Done, on a successful login, or after 10 minutes.

It works by injecting your keystrokes because Steam games only launch from a logged-in client, so a steamcmd-only token wouldn't be enough.

## Installing

The default `install_via` is `client`: `steam steam://install/<appid>`, then the bot presses Return on the install dialog a few times (best effort, I haven't checked the dialog text on the box). You can set `install_via: steamcmd` plus `steamcmd_user` to run `steamcmd +force_install_dir /srv/cinder/steam-lib +login <user> +app_update <id>` instead. That needs a one-time `steamcmd +login <user>` typed by you in a terminal as user cinder, and it might log her client out since one Steam account can hold one session.

Default caps from the policy file are 60 GB per game, 300 GB for the whole library, and always 20 GB spare on the disk. The size comes from the store page's storage requirement if it has one. Once the download starts the real `BytesToDownload` from `appmanifest_*.acf` is checked, and an oversize download gets cancelled and deleted. A watcher repeats that check every 20 seconds for everything in the library.

## Policy

`data/steam_policy.json`, editable from the dashboard:

- `adult` (default false): blocks games with required age 17+, ESRB M/AO or Steam content descriptors 1 to 5.
- `multiplayer` (default false): blocks anything with Valve Anti-Cheat, online PvP or co-op, MMO or cross-platform multiplayer, or multiplayer-only games, because a VAC or other anti-cheat ban on a bot account is bad for your account family.
- `allow` / `deny` lists of appids. Deny always wins. Allow overrides the adult, multiplayer and paid checks for that one game.
- Paid games are always refused (she owns nothing), so it's free games and demos.
- `others_launch` (default false): lets anyone launch or start a session of installed games. Otherwise only you can.

## Rendering, GPU and what will actually play

Hardware rendering for her desktop, the game GPU lease and the unit-by-unit device matrix are in docs/desktop-gpu.md. Without it her session has no GPU (`InaccessiblePaths` on /dev/nvidia*, /dev/dri) and the display is Xvfb, which only does software GL (llvmpipe) and software Vulkan (lavapipe). So only light 2D and low-poly games are playable. That's on purpose and the code doesn't assume a GPU. These are your options, and it's your call because each one breaks the "no GPU for cinder" wall and competes with training, Ollama, image and whisper for the 16 GB:
1. Leave it. Light games only.
2. A second Xorg on the NVIDIA GPU just for her (like `gpu-xorg` on :0 but on :3), and unblock /dev/nvidia* and /dev/dri only for the Steam, Sober and Modrinth units (`SandboxHost.Props`). Needs sudo, a unit file and a driver-matching Flatpak GL runtime (`org.freedesktop.Platform.GL.nvidia-580-196-07`).
3. VirtualGL on Xvfb. Same device exposure as 2.

The Steam client starts with `-no-cef-sandbox -cef-disable-gpu` so its UI works under the confinement and Ubuntu's user-namespace restriction.

Her units sit in `cinder.slice` for memory (MemoryMax 5 GB of the 14 GB host, swap 1 GB) and the Steam unit is capped at 4 GB. The play session also stops if MemAvailable drops under 700 MB (`GAME_MEM_FLOOR_MB`).

## Play session (`game_session`)

It runs in the background and returns right away. Each step (5 s apart) it refuses if a login window is up, grabs a frame, describes it with the vision model (adult or secret frames get swapped for a fixed "steer away" line), asks the chat model for up to 4 JSON actions (key, hold, click, move, wait, look, clickhold and so on, see docs/play.md) and does them. Keys go through the same checks as `desktop_key`. Commentary is optional, at most one line per 150 s, and goes through the normal `send_message` tool so the usual filters apply.

It hard stops at 60 minutes, on `/cinderplay steam off` or kill, when anyone DMs her or says "stop playing" or similar in chat, for training or the maintenance flag, when an image job holds the GPU, when MemAvailable goes under 700 MB, when the game closes, when a login window appears, or on an error. Before each think step it waits (up to 30 s) while a chat reply is being generated, so chat always beats the game.

Fast games and the shared perception pipeline (persistent capture, vision queue, reflex runner, game profiles) are in docs/fast-games.md.

## Network

The `inet cinder` nft table is a deny list (LAN, loopback ports, link-local) with policy accept, so she already has full internet for her browser and Vesktop. You can't do a Steam-only domain allow list in nft (it filters IPs, and Steam and CDN addresses change all the time) and it would break her browser, so I didn't change anything. If you want it strict the honest way is a proxy with a domain allow list, which is its own project.

## Prompt, scene and outfit

While something is playing, her prompt gets "you are playing X on your own desktop right now", `Life.DesktopActivity` says so, and the room auto-picker uses the `gamer` scene (the outfit picker already maps gamer to a jacket).

## Tests

xUnit, in `tests/Cinder.Tests/SteamTests.cs` and `LauncherTests.cs`: manifests, library scan, policy, caps, session stop conditions, route auth and secret redaction.

## Risks

- The Steam Subscriber Agreement forbids sharing accounts and automating the client in ways that look like cheating. An idle-looking bot account playing offline single-player games is a grey area. It's your account, so a ban costs you that account. Use a separate one, not your main.
- Multiplayer is blocked by default because of VAC and other anti-cheat.
- Never add payment info. Family-view and spending limits can't stop a stored card.
- Keep Steam Guard on, the phone approval is the only second factor.
- The login window is the one time her screen has a password field on it. The guard blocks every capture path I found (desktop tools, screenshot, clip, game loop, Activity stage). Any new capture tool must call `SteamGuard.Blocked()`.
- Proton under confinement and the install-dialog automation are untested on the box.
