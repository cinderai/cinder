# Roblox (Sober) and Minecraft (Modrinth App)

Code: `src/Cinder.Core/Steam/Launchers.cs`. Tools `launcher_status`, `launcher_install`, `launcher_launch`, `launcher_stop` (launcher is `roblox` or `minecraft`), plus the shared `game_session` and the Steam tools. Owner controls: `/cinderplay game <roblox|minecraft> <action>` and the Games card. The owner-only commands (`steam`, `game`, `control`, `train`) live in their own slash command `/cinderplay` because `/cinder` already sits at Discord's limit of 25 subcommands. Both are OFF until the owner turns them on. Policy: `data/launcher_policy.json`.

## Risks, honestly

Roblox
- Sober is unofficial. Roblox does not support Linux. Roblox terms forbid automation and exploits; a bot account that plays at human speed in an approved experience is unlikely to be noticed, but a ban is possible at any time and Roblox does not announce its rules for this. Use a fresh account, not one you care about.
- Keep her playing like a slow, ordinary player. The session loop acts every 5 s, 4 actions max, no memory scanning, no scripts, no teleport tricks. Do not add anything that looks like an exploit.
- Roblox has many minors. She must not chat with strangers, send friend requests, or use voice. What the code does: chat and voice are not exposed as tools; the session loop refuses the chat keys (`/`, Return) and `desktop_type` refuses while she is in a game, unless you turn "Roblox chat keys" on in the card (voice is never available); only experience ids you approved by hand can be launched. What the code can NOT do: it cannot change the account's own settings. Set these in the Roblox account yourself: Privacy, Who can message me / chat with me: No one; Communication and voice off; "Who can invite me to private servers": No one; friend requests off; age set correctly. Roblox DMs and friend requests from others are never read by her (she has no tool that reads them); the Discord DM rule is unchanged.
- Default to solo or private-server experiences. Public servers show her to strangers who can talk to her and who can report her.

Minecraft
- Use a dedicated Microsoft account. Treat it like any account: unique password, 2FA. The Microsoft login runs inside the Modrinth App window (see login below), so the password only goes to Microsoft's page.
- The server rules are yours: it is your own server (a Minecraft server on your LAN, e.g. 192.168.10.61:25565, online-mode, whitelist). Whitelist her name: `mcrcon "whitelist add <name>"`. Bot-like behaviour is fine there, but BetterGuard may flag fast scripted movement, so the loop is slow on purpose.
- She may join only servers in `minecraft.servers` of the policy. Default `ned` = `192.168.10.61:25565`. The address typed into Direct Connection comes from the policy, never from the model.
- Chat and commands are blocked the same way as Roblox (keys `t`, `/`, Return in a session; typing tool refuses in game).

General
- Do not let her join public servers or Roblox experiences with strangers unless you decide to approve one; each approval is one exact id or server name.
- All of this runs without a GPU. Minecraft at software rendering is a few frames per second at low render distance; Roblox/Sober probably needs real GPU rendering and may not run at all on llvmpipe. Same options as in docs/steam.md.

## Install (nothing needed with apt)

Already installed system-wide on cinder-host: `org.vinegarhq.Sober` 1.8.0 and `com.modrinth.ModrinthApp` 0.23.1 (flatpak 1.14.6, bubblewrap, xdg-desktop-portal). `launcher_install` just runs `flatpak info` and prints the exact `sudo flatpak install flathub <app>` command if one is missing. Her user data lives in `~/.var/app/<app>` under her home (the loop image on /srv/cinder, not the root disk); the units run with `FLATPAK_USER_DIR=/srv/cinder/home/cinder/.local/share/flatpak`. The flatpak runtimes themselves are system-wide on the root disk (already installed, nothing new). A matching GL runtime is only needed for GPU rendering.

Both apps are started with `flatpak run --no-documents-portal` (Modrinth also `--env=WEBKIT_DISABLE_DMABUF_RENDERER=1`). Without it bwrap fails with `Can't find source path /run/user/1001/doc/by-app/<app>`, because the document portal's fuse mount is not visible inside her confined unit. Checked on cinder-host 2026-12-06 with `NoNewPrivileges=yes` kept and the game-unit GPU access (docs/desktop-gpu.md): Sober starts, and its log shows `Vulkan Device: Quadro RTX 5000` and a swapchain, so it passes the graphics device check; it later aborted by itself (Roblox `ud2` after the 401 on the logged-out user lookup), not a GPU problem. Modrinth App opens its window on :2 and shows its splash; the first start took about 70 s on the slow disk and a first overlapping run hit `pool timed out` on its sqlite db, so never start a second copy at once. Nothing of these needs `LAUNCHER_ALLOW_NEW_PRIVS`.\n\nFlatpak under her confinement needs unprivileged user namespaces, the same NoNewPrivileges caveat as Proton (see steam.md, `LAUNCHER_ALLOW_NEW_PRIVS=1`). Untested on the box.

## Login flows

The brief asked for a Microsoft device-code flow in the Modrinth App. As far as I know the Modrinth App does not offer device code: "Add account" opens a Microsoft sign-in window inside the app. I have not been able to confirm that on the box. A device-code flow of our own would need an Azure app id approved for the Minecraft services API, so I did not build one.

What is built is the same safe pattern as Steam, for all three launchers:
1. Dashboard Games card, pick roblox or minecraft, "Open the login window". The bot starts the app and arms the login guard (her screen is hidden from her and from every capture tool, see steam.md).
2. "Show her screen" returns a PNG of her desktop to you only. You see the Microsoft code or page, or the Roblox login or quick-login code.
3. Type into her screen with the masked "type into her screen" box plus Tab, Enter, Esc buttons (xdotool stdin, never stored, never in argv, never in the audit log). Microsoft account: username, Next, password, then approve with the Authenticator number on your phone. Roblox: prefer Roblox's "Quick Login" code if the Sober app shows one, you enter the code in your own logged-in Roblox, no password ever touches her machine; otherwise type username and password.
4. Done, the guard releases.

The Microsoft or Roblox session cookies stay inside the app's own data.

## Roblox

`launcher_launch roblox <placeId>`: only ids in `roblox.places` (approve with `/cinderplay game roblox approve <id> <name>` or the card). It starts `flatpak run org.vinegarhq.Sober roblox://placeId=<id>` in its own unit (`cinder-sober`). The `roblox://` handling by Sober is from memory and unverified; if it ignores the argument, the app opens to its home and the status line says no game window yet. Playing is detected from the process plus a window titled "Roblox".

### Supervisor (Sober keeps closing)

Code: `LaunchersSupervisor.cs`. Sober has been closing itself (exit 0, SIGTERM from inside its sandbox) every 65 to 160 s on the GPU desktop and the cause is unknown, so launching Roblox marks it "wanted" and the periodic Steam tick (and the play loop's every-step check) reopens it.
- Wanted starts at a Roblox launch (`roblox_play`, `roblox_join`, `launcher_launch`) with the place id (0 = home), lasts an hour, and is stretched to cover a `game_session`. It is cleared by `Launchers.Stop`/`KillAll` (so `launcher_stop`, `/cinderplay game ... stop|off`, the owner kill switch), the end of a `game_session`, roblox being switched off, and a close seen while the owner has Take control on.
- It does nothing during `SteamGuard.ControlOn`, a training maintenance file or low memory.
- Process gone, or window gone 30 s after it had been seen: wait 3 s, look again, then reopen with the same GPU lease and `roblox://placeId=<id>` (or home). At most 6 reopens per 10 minutes; then it stops, prints `roblox: roblox keeps closing ...` once, and the line is in her prompt note (`Launchers.Trouble`) and the status. A new manual launch resets that.
- `game_session` no longer ends with "the game closed" right away when Roblox is wanted: it waits up to about 45 s for the window and tells the model "the game restarted, you are back on the loading screen", with stuck detection reset.
- Stats: last 20 run lifetimes (`sober_lifetimes` in memory state) and the restart total (`sober_restarts`). Shown in the roblox line of `launcher_status` and as `restarts`, `avg_life`, `runs`, `gave_up` on roblox in `/api/launchers`.

### Open Roblox and "hop on roblox <game>"

Code: `RobloxAsk.cs` (parsing, search, request state), `LaunchersRoblox.cs` (flow), tool `roblox_play`, pre-model hook `CinderCore.RobloxRequest` (text and voice, direct messages only).

- `open roblox`, `hop on roblox`, `lets play roblox` start Sober alone with no game (`launcher_launch roblox home` does the same). Same GPU path as a game launch. Allowed for the owner, and for others only when `others_launch` is on; Roblox must be switched on.
- `hop on roblox <game>`, `play <game> on roblox`, `jump on roadblocks <game>` (whisper mishearings like roblocks, roblux, ro blocks, hope for hop are tolerated). Chatter like "i like roblox" or "don't open roblox" is ignored.
- The game name goes to Roblox's public omni-search (`apis.roblox.com/search-api/omni-search`). The first result that is a real game (not sponsored, not `restricted` maturity, name passes the minor word filter) gives its root place id and a cleaned title. No result: she says she found nothing.
- A place already in `roblox.places` launches straight away. Any other place becomes a pending request (3 at most, 10 minutes). Nothing launches. She says in a few words that she is asking the owner.
- the owner answers in the Cinder Activity Screen tab (popup with Approve and play, Approve always, Deny; the Screen tab button gets a dot while one waits) or on the dashboard Games card. Approve launches that place once (a one-shot allowance, it is not added to the list). Approve always also adds it to `roblox.places`. Deny and expiry make her say "the owner said no" / "the owner never answered". The approve line and failures are also spoken or posted where she was asked (voice asks answer out loud).
- Owner only: the Activity shows and accepts asks only for the Discord user id equal to `OWNER_ID` (from the signed OAuth login). `GET /activity/api/roblox` and `POST /activity/api/roblox/answer` return 403 for everyone else and never include the request text; the SSE `asks` event is only written to the owner's stream. The dashboard route is `POST /api/launchers/request` (dashboard login, owner by definition). Asks cannot be created over HTTP at all, only by her chat flow.
- No thumbnail: the Activity's CSP only allows same-origin images, so the popup is text only.
- `RunContext.Owner` is now set from `OWNER_ID` in `CinderCore.Handle`, which the launcher tools rely on.

## Minecraft

Everything about Minecraft is a registry the owner edits: servers, modpacks and the link between them. Dashboard: Voice tab, "Minecraft servers and packs" card. Slash: `/cinderplay game minecraft <action>`.

### Servers (whitelist)

A server has a name, `host:port`, on or off, an optional "public address allowed" flag, the modpack it needs, a maximum session length in minutes (1 to 240, clamps `game_session`) and a note.

Rules the code enforces, in the registry and again at join time:
- The address is `host:port` with a dotted IPv4 or a DNS name. A DNS name is only accepted with the "public" flag (Minecraft follows `_minecraft._tcp` SRV records for a name on port 25565, so a name can redirect elsewhere); LAN servers are literal private IPs. Octal, hex, plain-number (`134744072`), short (`127.1`), IPv6 and anything with `@`, `;` or spaces is refused.
- A literal IP or every IP the name resolves to must be RFC1918 (10/8, 172.16/12, 192.168/16). Public addresses only with the "public" flag, set by hand per server (`server-public <name> on`). Loopback, link-local (169.254), 0.0.0.0, multicast and reserved are refused even with the flag.
- The port must be on the allowed port list (default 25565; `ports 25565,25570` or the dashboard field).
- For a name you flagged public, it is resolved again right before the address is typed and loopback, link-local or reserved answers are refused. Literal IPs cannot be redirected.
- The address typed into Direct Connection always comes from the registry, never from the LLM or chat. Old `launcher_policy.json` files (`servers` as a name to address map) still load; those entries count as already approved public.

### Modpacks

A pack has a name, a source, loader (NeoForge, Fabric, Forge, Quilt), Minecraft version, Java version and an install state.
- `instance`: an instance you already made in the Modrinth App (default pack `wwmine` = instance `WWMine`, NeoForge 1.21.1, Java 21, the WW server pack).
- `modrinth`: project slug plus version id. The bot looks the version up on api.modrinth.com, checks the slug matches the project, downloads the `.mrpack` from `cdn.modrinth.com` only (https, 1 GB cap, sha512 checked).
- `local`: a `.mrpack` or `.zip` you upload on the dashboard (chunked, 1 GB cap, stored under `/srv/cinder/minecraft/packs`, override with `MC_PACKS_DIR`; named by random id, never by your file name). It must be a real zip with no `..` or absolute paths, and an `.mrpack` needs `modrinth.index.json`, whose loader and Minecraft version fill the pack. The bot never extracts or runs it.

Install states: `registered` -> `staged` (file present, copied to her home `packs/` through her own user) -> `importing` (waiting for you to import it in the app) -> `installed` or `failed`. "Installed" means a folder with the instance name exists under `~/.var/app/com.modrinth.ModrinthApp/data/ModrinthApp/profiles/` (checked read-only as her user). Changing a pack's source or instance resets it to `registered`.

What the bot does NOT do: it does not write the Modrinth App's `app.db` or profile folders. The schema is undocumented, changes between versions and the app may be running, so a bad write could corrupt her profiles. The import itself is a manual step in the app (use Take control).

### Owner steps

1. Dashboard, Minecraft card: Packs. Either pick source `instance` and type the instance name, or `modrinth` with slug and version id, or `local`, choose the file, type a pack name, loader, version and Java (the mrpack fills what it knows) and Upload.
2. Save the pack, press Install or check. For modrinth and local packs it says where the file is. Take control, in the Modrinth App choose Add instance, From file, pick that file, name the instance exactly like the Instance field. Press Install or check again: it turns `installed`.
3. Servers: name, address, pack, max minutes, tick "public" for a server on the internet or any host name, only one you trust, Save server. Linking is the Pack dropdown on the server (`link <server> <pack>` in slash).
4. Join: Join now on the card, `/cinderplay game minecraft join <server>`, or ask her (`minecraft_join`, owner only unless "others may launch" is on).

What join checks, in order: Minecraft is on; server in the registry and on; port allowed; DNS answers allowed; the linked pack exists and is `installed`; no remote control session; then it opens the Modrinth App, clicks the pack's instance, checks the instance text is visible, presses Play, waits for the java process, and requires the java command line to contain `/profiles/<instance>` or (the pack's Minecraft version and loader name). Only then does it go Multiplayer, Direct Connection, type the registry address, Join Server. Anything else is refused and the address is never typed.

Tools for her: `minecraft_servers` (anyone, read only), `minecraft_install_pack <pack>` (owner), `minecraft_join <server>` (owner, or anyone with "others may launch"). `launcher_launch minecraft <server>` goes through the same join path. Every join, launch, refusal and registry change is a row in the Steam/launcher log (tool, target, outcome, who asked) shown in the card's log table.

Slash actions (`/cinderplay game launcher:minecraft action:...`): `servers`, `packs`, `server-add <name> <host:port>`, `server-del`, `server-public <name> on|off`, `pack-add <name> modrinth:<slug>:<version id>` or `instance:<name>`, `pack-del`, `link <server> <pack>`, `unlink <server>`, `install-pack <pack>`, `pack-done <pack>` (same as install-pack, re-checks), `ports 25565,25570`, `join <server>`. Uploading a file is dashboard only.

ModSync on the WW server demands the exact same ModSync version as the server. A pack that does not match gets "Incompatible client" at join; update the pack in the app first. The mod list lives on the Minecraft server (not read here); if you need it, see `/srv/minecraft/mods` there and `https://mods.example.net/sync/modsync.jar`.

Mouse in game: Minecraft grabs the pointer. The session loop uses `xdotool mousemove_relative` for the camera and `mousedown/mouseup` for attack and mine. Whether Xvfb delivers those as raw relative motion to a GLFW window with a grabbed pointer is not tested; if the camera does not turn, the fallback is the `xdotool` option `--sync` or running Minecraft in a nested Xephyr. Test with `/cinderplay game minecraft launch singleplayer` and a short session.

## Policy file

```
{
  "others_launch": false,
  "roblox": { "chat": false, "voice": false, "places": [ { "id": 123, "name": "Obby Fun" } ] },
  "minecraft": {
    "ports": [25565],
    "servers": [ { "name": "ned", "address": "192.168.10.61:25565", "enabled": true, "allow_public": false, "pack": "wwmine", "max_minutes": 60, "notes": "" } ],
    "packs": [ { "name": "wwmine", "source": "instance", "instance": "WWMine", "loader": "neoforge", "mc_version": "1.21.1", "java": "21", "state": "registered" } ],
    "instances": ["WWMine"], "singleplayer": true
  }
}
```
Bad names, addresses, pack files and states are dropped when the file is read. `voice` is always written false. Roblox experience ids and Steam appids are whitelisted as before and shown in the same card and policy summary. The steam log table on the Games card and the Minecraft log show who asked for each launch.

## Remote control of her screen

Owner only. Dashboard, Voice tab, Games card, "Take control of her screen". Slash: `/cinderplay control status|on|off|end`.

Flow: pick 15, 30 (default), 60 or 120 minutes and press Take control. A full-screen view of her desktop `:2` opens (JPEG about 1280 wide, about 3 frames a second, only while the tab is visible). Mouse move, click, double click, right click, scroll and drag go to her X session; keys go too (letters, Enter, Tab, arrows, F keys, Ctrl and Alt chords). The "paste text" box types text exactly as typing; the masked password box types and presses Enter. +15 min extends (never past 2 hours from the start). End control, the banner End button, the time running out, or `/cinderplay control off` stop it; `off` also blocks starting again until `/cinderplay control on`. A red banner shows on the whole dashboard while it is on.

Safety:
- Same auth as the rest of the dashboard (key, owner-only auth upstream), CSRF on every POST. Frames are GET only and only served while a session runs.
- While control is on: her play session is paused and ends when it starts (new ones refuse), every `desktop_*` tool, `screenshot`, `screen_clip`, launcher and Steam launch or install refuse with "the owner is using my screen", the Activity screen stage is blank, and she gets a note not to comment on what is on screen. `SteamGuard.Blocked()` and `SteamGuard.IsOpen` carry the new reason, so nothing leaks to Discord or the Activity.
- Frames go straight to your browser and are never written to disk, logged or given to a model.
- Typed text goes to `xdotool type --file -` on stdin, never argv (argv is world readable in /proc), and is never stored or logged. The audit log only has "control started for N min", "extended", and "ended/expired/killed after N events, M typed chunks". Mouse and key traffic is not audited row by row.
- Only whitelisted key names plus Ctrl, Alt and Shift go through. Super is never sent and Ctrl+Alt+Backspace, Ctrl+Alt+Delete and Ctrl+Alt+F-keys are refused (they can kill X or switch VT on a real Xorg).
- On end, expiry and kill, buttons 1, 2, 3 and Ctrl, Alt, Shift are released so a drag cannot stay stuck on her X.
- It uses the same confined `DesktopRunner` as her desktop tools (`DISPLAY` and `XAUTHORITY` from config), so it works on the software Xvfb `:2` and the planned root nvidia Xorg `:2` alike. The frame uses ffmpeg x11grab through the same environment.

The kill switch (dashboard, or `/cinderplay control off`) ends the session and keeps control disabled until `/cinderplay control on`.

Do not leave a password manager or a card page on her screen when you end. The browser view shows exactly what is on her screen, including anything you typed in clear text boxes.

## Kill switches

`/cinderplay game <launcher> off` stops that app. `/cinderplay steam kill` (or Kill all games on the card) stops the game, the session, Steam, Roblox and Minecraft. `/cinderplay steam off` stops the session and Steam. A DM to her or "stop playing" in chat ends a running session; training, an image job on the GPU, low memory, or the game closing do too.
