# Roblox (Sober) and Minecraft (Modrinth App)

Code: `src/Cinder.Core/Steam/Launchers.cs`. The tools are `launcher_status`, `launcher_install`, `launcher_launch`, `launcher_stop` (launcher is `roblox` or `minecraft`), plus the shared `game_session` and the Steam tools. You control it with `/cinderplay game <roblox|minecraft> <action>` and the Games card. The owner-only commands (`steam`, `game`, `control`, `train`) are in their own slash command `/cinderplay` because `/cinder` is already at Discord's limit of 25 subcommands. Roblox and Minecraft are both OFF until you turn them on. Policy lives in `data/launcher_policy.json`.

## Risks

Roblox
- Sober is unofficial and Roblox doesn't support Linux. Roblox terms forbid automation and exploits. A bot account playing at human speed in an approved experience probably won't get noticed, but it can be banned at any time and Roblox doesn't announce its rules for this. Use a fresh account you don't care about.
- Keep her playing like a slow, ordinary player. The session loop acts every 5 s, 4 actions max, no memory scanning, no scripts, no teleport tricks. Don't add anything that looks like an exploit.
- Roblox has a lot of minors. She must not chat with strangers, send friend requests or use voice. In the code, chat and voice aren't exposed as tools, the session loop refuses the chat keys (`/`, Return) and `desktop_type` refuses while she's in a game, unless you turn "Roblox chat keys" on in the card (voice is never available). Only experience ids you approved by hand can be launched. The code can't change the account's own settings though, so set these in the Roblox account yourself: Privacy, Who can message me / chat with me: No one; Communication and voice off; "Who can invite me to private servers": No one; friend requests off; age set correctly. She has no tool that reads Roblox DMs or friend requests from others, so she never sees them. The Discord DM rule is unchanged.
- Stick to solo or private-server experiences. Public servers show her to strangers who can talk to her and report her.

Minecraft
- Use a dedicated Microsoft account and treat it like any other: unique password, 2FA. The Microsoft login happens inside the Modrinth App window (see login below), so the password only goes to Microsoft's page.
- The server rules are yours, since it's your own server (a Minecraft server on your LAN, e.g. 192.168.10.61:25565, online-mode, whitelist). Whitelist her name: `mcrcon "whitelist add <name>"`. Bot-like behaviour is fine there, but BetterGuard might flag fast scripted movement, so the loop is slow on purpose.
- She can only join servers in `minecraft.servers` of the policy. Default `ned` = `192.168.10.61:25565`. The address typed into Direct Connection comes from the policy, never from the model.
- Chat and commands are blocked like on Roblox (keys `t`, `/`, Return in a session, and the typing tool refuses in game).

General
- Don't let her join public servers or Roblox experiences with strangers unless you decide to approve one. Each approval is one exact id or server name.
- Without the GPU desktop (docs/desktop-gpu.md) it's all software rendering. Minecraft then does a few frames per second at low render distance, and Roblox/Sober probably needs real GPU rendering and might not run at all on llvmpipe. Same options as in docs/steam.md.

## Install (nothing needed with apt)

`org.vinegarhq.Sober` 1.8.0 and `com.modrinth.ModrinthApp` 0.23.1 are already installed system-wide on cinder-host (flatpak 1.14.6, bubblewrap, xdg-desktop-portal). `launcher_install` just runs `flatpak info`, and if one is missing it prints the exact `sudo flatpak install flathub <app>` command. Her user data is in `~/.var/app/<app>` under her home (the loop image on /srv/cinder, not the root disk) and the units run with `FLATPAK_USER_DIR=/srv/cinder/home/cinder/.local/share/flatpak`. The flatpak runtimes are system-wide on the root disk (already there, nothing new). You only need a matching GL runtime for GPU rendering.

Both apps start with `flatpak run --no-documents-portal` (Modrinth also gets `--env=WEBKIT_DISABLE_DMABUF_RENDERER=1`). Without that, bwrap fails with `Can't find source path /run/user/1001/doc/by-app/<app>`, because her confined unit can't see the document portal's fuse mount. Checked on cinder-host 2026-12-06 with `NoNewPrivileges=yes` kept and the game-unit GPU access (docs/desktop-gpu.md). Sober starts and its log shows `Vulkan Device: Quadro RTX 5000` and a swapchain, so it passes the graphics device check. Later it aborted by itself (Roblox `ud2` after the 401 on the logged-out user lookup), which isn't a GPU problem. Modrinth App opens its window on :2 and shows its splash. The first start took about 70 s on the slow disk, and an overlapping first run hit `pool timed out` on its sqlite db, so never start a second copy at once. None of this needed `LAUNCHER_ALLOW_NEW_PRIVS`.

Flatpak under her confinement does need unprivileged user namespaces, same NoNewPrivileges catch as Proton. If bwrap errors show up anyway there's `LAUNCHER_ALLOW_NEW_PRIVS=1`, see steam.md.

## Login flows

There's no device-code login. As far as I know the Modrinth App doesn't offer it, "Add account" opens a Microsoft sign-in window inside the app (I haven't confirmed that on the box). Doing our own device-code flow would need an Azure app id approved for the Minecraft services API, so I didn't build one.

What's there is the same safe pattern as Steam, for all three launchers:
1. On the dashboard Games card pick roblox or minecraft and press "Open the login window". The bot starts the app and arms the login guard (her screen is hidden from her and from every capture tool, see steam.md).
2. "Show her screen" returns a PNG of her desktop to you only, so you see the Microsoft code or page, or the Roblox login or quick-login code.
3. Type into her screen with the masked "type into her screen" box plus the Tab, Enter and Esc buttons (xdotool stdin, never stored, never in argv, never in the audit log). For a Microsoft account that's username, Next, password, then approve with the Authenticator number on your phone. For Roblox, use its "Quick Login" code if the Sober app shows one. You enter the code in your own logged-in Roblox and no password ever touches her machine. Otherwise type username and password.
4. Press Done and the guard releases.

The Microsoft or Roblox session cookies stay inside the app's own data.

## Roblox

`launcher_launch roblox <placeId>` only takes ids in `roblox.places` (approve them with `/cinderplay game roblox approve <id> <name>` or the card). It starts `flatpak run org.vinegarhq.Sober roblox://placeId=<id>` in its own unit (`cinder-sober`). The part where Sober handles `roblox://` is from memory and unverified. If it ignores the argument the app just opens to its home and the status line says there's no game window yet. "Playing" means the process is there plus a window titled "Roblox".

### Supervisor (Sober keeps closing)

Code: `LaunchersSupervisor.cs`. Sober keeps closing itself on the GPU desktop (exit 0, SIGTERM from inside its sandbox) every 65 to 160 s and I don't know why. So launching Roblox marks it "wanted", and the periodic Steam tick (plus the play loop's check on every step) reopens it.
- Wanted starts at a Roblox launch (`roblox_play`, `roblox_join`, `launcher_launch`) with the place id (0 = home). It lasts an hour, stretched to cover a `game_session`. It's cleared by `Launchers.Stop`/`KillAll` (so `launcher_stop`, `/cinderplay game ... stop|off`, the owner kill switch), the end of a `game_session`, turning roblox off, and a close seen while you have Take control on.
- It does nothing during `SteamGuard.ControlOn`, while there's a training maintenance file, or when memory is low.
- If the process is gone, or the window is gone 30 s after it was seen, it waits 3 s, looks again, then reopens with the same GPU lease and `roblox://placeId=<id>` (or home). Max 6 reopens per 10 minutes. After that it stops, prints `roblox: roblox keeps closing ...` once, and the line goes in her prompt note (`Launchers.Trouble`) and the status. A new manual launch resets that.
- When Roblox is wanted, `game_session` doesn't end with "the game closed" right away. It waits up to about 45 s for the window and tells the model "the game restarted, you are back on the loading screen", with stuck detection reset.
- Stats are the last 20 run lifetimes (`sober_lifetimes` in memory state) and the restart total (`sober_restarts`). They show in the roblox line of `launcher_status` and as `restarts`, `avg_life`, `runs`, `gave_up` on roblox in `/api/launchers`.

### Open Roblox and "hop on roblox <game>"

Code: `RobloxAsk.cs` (parsing, search, request state), `LaunchersRoblox.cs` (flow), tool `roblox_play`, pre-model hook `CinderCore.RobloxRequest` (text and voice, direct messages only).

- `open roblox`, `hop on roblox`, `lets play roblox` start just Sober with no game (`launcher_launch roblox home` does the same). Same GPU path as a game launch. You can always do it, others only when `others_launch` is on, and Roblox has to be switched on.
- `hop on roblox <game>`, `play <game> on roblox`, `jump on roadblocks <game>` (whisper mishearings like roblocks, roblux, ro blocks, hope for hop are tolerated). Chatter like "I like roblox" or "don't open roblox" is ignored.
- The game name goes to Roblox's public omni-search (`apis.roblox.com/search-api/omni-search`). The first result that's a real game (not sponsored, not `restricted` maturity, name passes the minor word filter) gives the root place id and a cleaned title. If there's none she says she found nothing.
- A place already in `roblox.places` launches right away. Any other place becomes a pending request (3 at most, 10 minutes) and nothing launches. She says in a few words that she's asking you.
- You answer in the Cinder Activity Screen tab (popup with Approve and play, Approve always, Deny, and the Screen tab button gets a dot while one waits) or on the dashboard Games card. Approve launches that place once (a one-shot allowance, it isn't added to the list). Approve always also adds it to `roblox.places`. Deny and expiry make her say "the owner said no" / "the owner never answered". The approve line and failures also get spoken or posted wherever she was asked (voice asks are answered out loud).
- Owner only: the Activity only shows and accepts asks for the Discord user id equal to `OWNER_ID` (from the signed OAuth login). `GET /activity/api/roblox` and `POST /activity/api/roblox/answer` return 403 for everyone else and never include the request text, and the SSE `asks` event is only written to the owner's stream. The dashboard route is `POST /api/launchers/request` (dashboard login, so it's you by definition). Nobody can create asks over HTTP at all, only her chat flow does.
- No thumbnail. The Activity's CSP only allows same-origin images, so the popup is text only.
- `CinderCore.Handle` now sets `RunContext.Owner` from `OWNER_ID`, and the launcher tools rely on that.

## Minecraft

Minecraft is a registry you edit: servers, modpacks and which pack goes with which server. It's on the dashboard (Voice tab, "Minecraft servers and packs" card) and in `/cinderplay game minecraft <action>`.

### Servers (whitelist)

A server has a name, `host:port`, on or off, an optional "public address allowed" flag, the modpack it needs, a max session length in minutes (1 to 240, clamps `game_session`) and a note.

The code enforces these rules, in the registry and again at join time:
- The address is `host:port` with a dotted IPv4 or a DNS name. A DNS name is only accepted with the "public" flag (Minecraft follows `_minecraft._tcp` SRV records for a name on port 25565, so a name can redirect somewhere else), which means LAN servers are literal private IPs. Octal, hex, plain-number (`134744072`), short (`127.1`), IPv6 and anything with `@`, `;` or spaces is refused.
- A literal IP, or every IP the name resolves to, has to be RFC1918 (10/8, 172.16/12, 192.168/16). Public addresses need the "public" flag, set by hand per server (`server-public <name> on`). Loopback, link-local (169.254), 0.0.0.0, multicast and reserved are refused even with the flag.
- The port has to be on the allowed port list (default 25565, change it with `ports 25565,25570` or the dashboard field).
- A name you flagged public gets resolved again right before the address is typed, and loopback, link-local or reserved answers are refused. Literal IPs can't be redirected.
- The address typed into Direct Connection always comes from the registry, never from the LLM or chat. Old `launcher_policy.json` files (`servers` as a name to address map) still load, and those entries count as already approved public.

### Modpacks

A pack has a name, a source, loader (NeoForge, Fabric, Forge, Quilt), Minecraft version, Java version and an install state. The source is one of:
- `instance`: an instance you already made in the Modrinth App (default pack `wwmine` = instance `WWMine`, NeoForge 1.21.1, Java 21, the WW server pack).
- `modrinth`: project slug plus version id. The bot looks the version up on api.modrinth.com, checks the slug matches the project, and downloads the `.mrpack` from `cdn.modrinth.com` only (https, 1 GB cap, sha512 checked).
- `local`: a `.mrpack` or `.zip` you upload on the dashboard (chunked, 1 GB cap, stored under `/srv/cinder/minecraft/packs`, override with `MC_PACKS_DIR`, named by random id and never by your file name). It has to be a real zip with no `..` or absolute paths, and an `.mrpack` needs `modrinth.index.json`, whose loader and Minecraft version fill in the pack. The bot never extracts or runs it.

Install states go `registered` -> `staged` (file is there, copied to her home `packs/` through her own user) -> `importing` (waiting for you to import it in the app) -> `installed` or `failed`. "Installed" means a folder with the instance name exists under `~/.var/app/com.modrinth.ModrinthApp/data/ModrinthApp/profiles/` (checked read-only as her user). Changing a pack's source or instance puts it back to `registered`.

The bot doesn't write the Modrinth App's `app.db` or profile folders. The schema is undocumented, changes between versions and the app might be running, so one bad write could corrupt her profiles. You do the import by hand in the app (use Take control).

### Owner steps

1. Dashboard, Minecraft card, Packs. Either pick source `instance` and type the instance name, or `modrinth` with slug and version id, or `local`: choose the file, type a pack name, loader, version and Java (the mrpack fills what it knows) and Upload.
2. Save the pack and press Install or check. For modrinth and local packs it tells you where the file is. Take control, choose Add instance, From file in the Modrinth App, pick that file and name the instance exactly like the Instance field. Press Install or check again and it turns `installed`.
3. Servers: name, address, pack, max minutes, then Save server. Tick "public" for a server on the internet or any host name, and only one you trust. The Pack dropdown on the server links them (`link <server> <pack>` in slash).
4. Join with Join now on the card, `/cinderplay game minecraft join <server>`, or ask her (`minecraft_join`, only you unless "others may launch" is on).

Join checks these in order: Minecraft is on, the server is in the registry and on, the port is allowed, the DNS answers are allowed, the linked pack exists and is `installed`, and there's no remote control session. Then it opens the Modrinth App, clicks the pack's instance, checks the instance text is visible, presses Play, waits for the java process, and requires the java command line to contain `/profiles/<instance>` or (the pack's Minecraft version and loader name). Only after that does it go Multiplayer, Direct Connection, type the registry address, Join Server. Anything else gets refused and the address is never typed.

Her tools are `minecraft_servers` (anyone, read only), `minecraft_install_pack <pack>` (owner) and `minecraft_join <server>` (owner, or anyone with "others may launch"). `launcher_launch minecraft <server>` goes through the same join path. Every join, launch, refusal and registry change is a row in the Steam/launcher log (tool, target, outcome, who asked), shown in the card's log table.

Slash actions (`/cinderplay game launcher:minecraft action:...`): `servers`, `packs`, `server-add <name> <host:port>`, `server-del`, `server-public <name> on|off`, `pack-add <name> modrinth:<slug>:<version id>` or `instance:<name>`, `pack-del`, `link <server> <pack>`, `unlink <server>`, `install-pack <pack>`, `pack-done <pack>` (same as install-pack, checks again), `ports 25565,25570`, `join <server>`. Uploading a file is dashboard only.

ModSync on the WW server wants the exact same ModSync version as the server. A pack that doesn't match gets "Incompatible client" at join, so update the pack in the app first. The mod list lives on the Minecraft server (not read here). If you need it, look in `/srv/minecraft/mods` there and at `https://mods.example.net/sync/modsync.jar`.

Minecraft grabs the mouse pointer in game. The session loop uses `xdotool mousemove_relative` for the camera and `mousedown/mouseup` for attack and mine. I haven't tested whether Xvfb delivers those as raw relative motion to a GLFW window with a grabbed pointer. If the camera doesn't turn, fall back to the `xdotool` option `--sync` or run Minecraft in a nested Xephyr. Test with `/cinderplay game minecraft launch singleplayer` and a short session.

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
Bad names, addresses, pack files and states get dropped when the file is read. `voice` is always written false. Roblox experience ids and Steam appids are whitelisted as before and show up in the same card and policy summary. The steam log table on the Games card and the Minecraft log show who asked for each launch.

## Remote control of her screen

Owner only. It's on the dashboard (Voice tab, Games card, "Take control of her screen") and in `/cinderplay control status|on|off|end`.

Pick 15, 30 (default), 60 or 120 minutes and press Take control. A full-screen view of her desktop `:2` opens (JPEG about 1280 wide, about 3 frames a second, only while the tab is visible). Mouse move, click, double click, right click, scroll and drag go to her X session, and so do keys (letters, Enter, Tab, arrows, F keys, Ctrl and Alt chords). The "paste text" box types text exactly like typing it, and the masked password box types and presses Enter. +15 min extends (never past 2 hours from the start). It stops on End control, the banner End button, the time running out, or `/cinderplay control off`, and `off` also blocks starting again until `/cinderplay control on`. A red banner shows on the whole dashboard while it's on.

Safety:
- Same auth as the rest of the dashboard (key, owner-only auth upstream), CSRF on every POST. Frames are GET only and only served while a session runs.
- While control is on, her play session ends when control starts (new ones are refused), every `desktop_*` tool, `screenshot`, `screen_clip`, launcher and Steam launch or install refuses with "the owner is using my screen", the Activity screen stage is blank, and she gets a note not to comment on what's on screen. `SteamGuard.Blocked()` and `SteamGuard.IsOpen` carry the new reason, so nothing leaks to Discord or the Activity.
- Frames go straight to your browser. They're never written to disk, logged or given to a model.
- Typed text goes to `xdotool type --file -` on stdin, never argv (argv is world readable in /proc), and is never stored or logged. The audit log only has "control started for N min", "extended", and "ended/expired/killed after N events, M typed chunks". Mouse and key traffic isn't audited row by row.
- Only whitelisted key names plus Ctrl, Alt and Shift get through. Super is never sent, and Ctrl+Alt+Backspace, Ctrl+Alt+Delete and Ctrl+Alt+F-keys are refused (they can kill X or switch VT on a real Xorg).
- On end, expiry and kill, buttons 1, 2, 3 and Ctrl, Alt, Shift are released so a drag can't stay stuck on her X.
- It uses the same confined `DesktopRunner` as her desktop tools (`DISPLAY` and `XAUTHORITY` from config), so it works on the software Xvfb `:2` and the root nvidia Xorg `:2` alike. The frame comes from ffmpeg x11grab through the same environment.

The kill switch (dashboard, or `/cinderplay control off`) ends the session and keeps control disabled until `/cinderplay control on`.

Don't leave a password manager or a card page on her screen when you end. The browser view shows exactly what's on her screen, including anything you typed in clear text boxes.

## Kill switches

`/cinderplay game <launcher> off` stops that app. `/cinderplay steam kill` (or Kill all games on the card) stops the game, the session, Steam, Roblox and Minecraft. `/cinderplay steam off` stops the session and Steam. A DM to her or "stop playing" in chat ends a running session, and so do training, an image job on the GPU, low memory, or the game closing.
