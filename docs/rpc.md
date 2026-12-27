# Her desktop activity (discord rpc bridge)

She's a bot account, so there's no way to run a Discord client on her desktop. Sober, Modrinth and some Steam games look for one by opening `$XDG_RUNTIME_DIR/discord-ipc-0..9`, so `cinder rpc-serve` pretends to be it.

## Pieces

`src/Cinder.Core/Rpc/RpcServer.cs` is a unix socket server. Frames are a little-endian opcode, length and JSON (handshake, FRAME, CLOSE, PING, PONG). It answers READY with a made-up user, takes `SET_ACTIVITY` (null clears it) and politely answers `SUBSCRIBE`, `UNSUBSCRIBE`, `CONNECTIONS_CALLBACK` and the rest. An activity lasts as long as its socket and the process on the other end. That pid comes from `SO_PEERCRED`, because flatpak apps have their own pid namespace and the pid they claim is no good.

`RpcState` writes the merged activity list to `/srv/cinder/rpc/activity.json`, atomically (tmp file + rename), on every change (at most once a second) and every 15 s as a heartbeat. If the file is older than 45 s the bridge counts as down.

`src/Cinder.Core/Rpc/RpcPresence.cs` runs in the bot. Every 15 s it reads that file, takes the freshest live activity, looks up the app name (`GET https://discord.com/api/v10/applications/<client_id>/rpc`, cached), filters the text and sets her presence to `playing <app>`, with `details · state` as the state plus the start time. With no activity it falls back to `Steam.NowPlaying` (Steam game, `Roblox` with the place as state, `Minecraft` with the server as state), and with nothing at all her saved status comes back. `SelfStatus` waits while this is active. It's skipped during training and for 30 minutes after you set a status by hand.

State and timestamps are sent by reflecting into Discord.Net's gateway call (`RichPresence.cs`). If that breaks she still gets the plain `Playing <app>`.

You can switch it with `rpc_on` (default on), `/cinderplay rpc on|off|status` or the checkbox on the dashboard Games card.

## Install (nothing is installed until you run this)

    sudo scripts/rpc-setup.sh --check
    sudo scripts/rpc-setup.sh --apply
    sudo scripts/rpc-setup.sh --rollback

`--apply` makes `/srv/cinder/rpc` (cinder:ned, 2775), installs and starts `cinder-rpc.service` (User=cinder, cinder.slice, no IP network, unix sockets only), adds `--filesystem=xdg-run/discord-ipc-0` for Sober and Modrinth as user overrides in her flatpak dir, and sets `discord_rpc_enabled` to true in Sober's config. Backups go to `/srv/cinder/backup/rpc-<time>`. Apps only see the socket when they start after the service is up.

## Risks

- Apps think there's a real Discord client and send it their activity (game, party size, sometimes a join secret, Sober's server region). The only way any of that leaves the box is her bot presence, which only carries the app name, details and state after the text filter. Join buttons stay off in Sober.
- Roblox server names are written by random users. Anything that fails the filter is dropped and only the game name shows.
- Presence updates are limited to one per 15 s. After a Discord reconnect the state and time are gone (just `Playing <app>`) until the activity changes.
