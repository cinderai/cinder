# Steam on her desktop

Nothing here is deployed yet. The code is on branch `steam` of cinder-cs.

## What it does

Her confined desktop `:2` (Xvfb, user `cinder`, `cinder.slice`) can run Steam. Tools she gets: `steam_status`, `steam_search`, `steam_install`, `steam_launch`, `steam_stop`, `steam_uninstall`, `game_session`. Everything except status, search and stop is owner-only unless `others_launch` is on in `data/steam_policy.json`.

Owner controls (own slash command `/cinderplay`, because `/cinder` is at Discord's 25 subcommand limit): `/cinderplay steam <action>` (status, on, off, install, launch, stop, uninstall, session, allow, deny, unlist, adult, multiplayer, others, policy, kill, login) and the Games card on the dashboard Voice tab (`/api/steam*`, CSRF, audited by route name only).

Steam is OFF until the owner turns it on (`/cinderplay steam on`).

## Where things live (nothing big on the root disk)

- Steam client: `/srv/cinder/home/cinder/.steam/debian-installation` (her home is a 120 GB loop image on `/srv/cinder`, not the root disk).
- Library: `/srv/cinder/steam-lib/steamapps` on the 885 GB disk. `steam-setup.sh` makes `steamapps` in the Steam root a symlink to it, so the client and steamcmd share one library, Proton prefixes (`compatdata`) and shader caches included.
- steamcmd: `/srv/cinder/home/cinder/steamcmd`. Optional, only used when `install_via` is `steamcmd`.
- Proton GE: `compatibilitytools.d` in the Steam root.
- Setup script temp and caches: `/srv/cinder/home/cinder/.cache/steam-dl` (`/srv/cinder/tmp` is not writable by cinder).
- Policy: `data/steam_policy.json` next to the bot database (`/srv/cinder/app/data/`).

## What is already on cinder-host (checked 2026-12-06)

steam-installer, steam-libs (amd64 and i386), libc6:i386, libgl1:i386, libnvidia-gl-580:i386, libvulkan1:i386, mesa-vulkan-drivers:i386, wmctrl, xdotool, xvfb, flatpak 1.14.6 with Sober 1.8.0 and Modrinth App 0.23.1 installed system-wide. The Steam client was already bootstrapped on 2026-12-05. So the apt list is empty and the root disk impact is 0.

## Steps for the owner

1. Run the setup as her user (it logs to `/srv/cinder/home/cinder/steam-setup.log`):
   `ssh user@cinder-host 'sudo -u cinder env HOME=/srv/cinder/home/cinder /srv/cinder/app/scripts/steam-setup.sh --dry'` and then without `--dry`. Copy `scripts/steam-setup.sh` to cinder-host first. Exit code 2 means it printed sudo commands for you.
2. Sudo commands to approve (impact on the root disk in brackets):
   - `sudo install -d -o cinder -g cinder -m 755 /srv/cinder/steam-lib` [0, lives on /srv/cinder]
   - Nothing else. Ubuntu already ships AppArmor profiles for `steam` and `flatpak` that allow user namespaces. Untested on the box: her units run with NoNewPrivileges, which can stop those profiles from applying to Proton's pressure-vessel or Flatpak's bwrap. If games fail with bwrap errors, set `LAUNCHER_ALLOW_NEW_PRIVS=1` in `/srv/cinder/cs/cinder-cs.env`, which drops NoNewPrivileges for the Steam, Sober and Modrinth units only (she still has no sudo).
3. Create a free Steam account for her with no payment method, no purchases ever. Do NOT add a card or Steam Wallet funds. Turn on Steam Guard.
4. Deploy the bot (you do that), then `/cinderplay steam on`.
5. Log in once, see below. For any login the quickest way is now the live remote control in docs/launchers.md (Take control).
6. Add friends from your own account if you want to play together, and keep her friend requests and chat set to friends only in the account's privacy settings. She has no tool to add friends or chat in Steam.
7. Tell her `steam_search`, or give her appids. Everything is free-only.

## Login (design)

The password never goes through her LLM, the database, the command line, logs or Discord.

1. On the dashboard Games card press "Open the login window" with `steam` selected. The bot starts the Steam client in its own unit and arms the login guard: while the guard is armed or a window titled like "Sign in to Steam" or "Steam Guard" exists, `desktop_look`, `desktop_click_text`, `desktop_type`, `desktop_key`, `screenshot`, `screen_clip`, the game session loop and the Activity screen stage all refuse or blank her screen.
2. Type username, password and optional Steam Guard code into the masked fields and press "Sign in to Steam". `POST /api/steam/login` types them into her login window with `xdotool type --file -`, so the secret is on stdin only, never in argv. The password is cleared from the browser field immediately. Audit rows store the route name only.
3. If Steam asks for a Guard code or phone approval: approve on the phone, or type the code with the "type into her screen" box (also stdin only), then Done. "Show her screen" fetches a PNG of her desktop for you only (owner key).
4. The refresh token stays inside Steam's own files (`config/loginusers.vdf`, `ssfn`, config.vdf). Nothing of it is read except the account name and the active user id from `registry.vdf`.
5. The guard releases on Done, on successful login, or after 10 minutes.

This is option (a) from the brief (owner-only injected keystrokes) because Steam games can only launch from a logged-in client, so a steamcmd-only token would not be enough.

## Installing

Default `install_via` is `client`: `steam steam://install/<appid>` then the bot presses Return on the install dialog a few times (best effort, the dialog text is not verified on the box). Optional `install_via: steamcmd` plus `steamcmd_user` runs `steamcmd +force_install_dir /srv/cinder/steam-lib +login <user> +app_update <id>`, which needs a one-time `steamcmd +login <user>` typed by you in a terminal as user cinder (and may log her client out: one Steam account can hold one session).

Caps (policy file, defaults): 60 GB per game, 300 GB total library, always 20 GB spare on the disk. Size comes from the store page's storage requirement when it has one; after the download starts the real `BytesToDownload` from `appmanifest_*.acf` is checked and an oversize download is cancelled and deleted. A 20 second watcher repeats that check for everything in the library.

## Policy

`data/steam_policy.json`, editable from the dashboard:

- `adult` (default false): blocks games with required age 17+, ESRB M/AO or Steam content descriptors 1 to 5.
- `multiplayer` (default false): blocks anything with Valve Anti-Cheat, online PvP or co-op, MMO or cross-platform multiplayer, or multiplayer-only games. Reason: a VAC or other anti-cheat ban on a bot account is bad for your account family.
- `allow` / `deny` lists of appids. Deny always wins. Allow overrides adult, multiplayer and paid checks for that game only.
- Paid games are always refused (she owns nothing), free games and demos only.
- `others_launch` (default false): anyone may launch or start a session of installed games. Default is owner only.

## Rendering, GPU and what will actually play

Hardware rendering for her desktop, the game GPU lease and the unit-by-unit device matrix are in docs/desktop-gpu.md (branch `gpu`, not applied yet). Until that is applied: her session has no GPU (`InaccessiblePaths` on /dev/nvidia*, /dev/dri) and the display is Xvfb, which only does software GL (llvmpipe) and software Vulkan (lavapipe). So only light 2D and low-poly games are playable. This is by design and the code does not assume a GPU. Options, all of them the owner's decision because each one breaks the "no GPU for cinder" wall and competes with training, Ollama, image and whisper for the 16 GB:
1. Leave it. Light games only.
2. A second Xorg on the NVIDIA GPU just for her (like `gpu-xorg` on :0 but on :3), and unblock /dev/nvidia* and /dev/dri only for the Steam, Sober and Modrinth units (`SandboxHost.Props`). Needs sudo, a unit file and a driver-matching Flatpak GL runtime (`org.freedesktop.Platform.GL.nvidia-580-196-07`).
3. VirtualGL on Xvfb. Same device exposure as 2.

The Steam client is started with `-no-cef-sandbox -cef-disable-gpu` so its UI works under the confinement and Ubuntu's user-namespace restriction.

Memory: her units sit in `cinder.slice` (MemoryMax 5 GB of the 14 GB host, swap 1 GB). The Steam unit is capped at 4 GB. The play session also stops if MemAvailable drops under 1200 MB.

## Play session (`game_session`)

Runs in the background, returns immediately. Each step (5 s apart): refuse if a login window is up, grab a frame, describe it with the vision model (adult or secret frames are replaced by a fixed "steer away" line), ask the chat model for up to 4 JSON actions (key, hold, click, move, wait, look, clickhold), act. Keys go through the same checks as `desktop_key`. Commentary is optional and rate-limited to one line per 150 s, sent through the normal `send_message` tool so the usual filters apply.

Hard stops: 60 minutes max, `/cinderplay steam off` or kill, anyone DMing her, anyone saying "stop playing" or similar in chat, training or the maintenance flag, an image job holding the GPU, MemAvailable under 1200 MB, the game closing, a login window appearing, an error. Before each think step it waits (up to 30 s) while a chat reply is being generated, so chat always beats the game.

Fast games and the shared perception pipeline (persistent capture, vision queue, reflex runner, game profiles) are in docs/fast-games.md.

## Network

The `inet cinder` nft table is a deny list (LAN, loopback ports, link-local) with policy accept, so she already has full internet for her browser and Vesktop. A Steam-only domain allow list cannot be done in nft (it filters IPs, Steam and CDN addresses change constantly) and would break her browser. Nothing was changed. If you want it strict, the honest way is a proxy with a domain allow list, which is a separate project.

## Prompt, scene and outfit

While something plays, her prompt gets "you are playing X on your own desktop right now", `Life.DesktopActivity` says so, and the room auto-picker uses the `gamer` scene (the outfit picker already maps gamer to a jacket).

## Tests

xUnit in `tests/Cinder.Tests/SteamTests.cs` and `LauncherTests.cs`: manifests, library scan, policy, caps, session stop conditions, route auth and secret redaction.

## Risks

- Steam Subscriber Agreement forbids sharing accounts and automating the client in ways that look like cheating; an idle-looking bot account playing offline single-player games is a grey area. The account is yours, so a ban costs that account. Use a separate account, not your main.
- VAC and other anti-cheat: multiplayer is blocked by default exactly for this.
- Never add payment info. Family-view and spending limits cannot stop a stored card.
- Steam Guard: keep it on, the phone approval is the only second factor.
- The login window is the one time her screen holds a password field; the guard blocks every capture path I found (desktop tools, screenshot, clip, game loop, Activity stage). Any new capture tool must call `SteamGuard.Blocked()`.
- Proton under confinement and the install-dialog automation are untested on the box.
