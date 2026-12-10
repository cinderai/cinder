# Her desktop activity (discord rpc bridge)

She is a bot account, so no Discord client can run on her desktop. Apps (Sober, Modrinth, some Steam games) look for a Discord client by opening `$XDG_RUNTIME_DIR/discord-ipc-0..9`. `cinder rpc-serve` plays that client.

## Pieces

- `src/Cinder.Core/Rpc/RpcServer.cs`: unix socket server (frames: little-endian opcode + length + JSON; handshake, FRAME, CLOSE, PING, PONG). Answers READY with a made-up user, takes `SET_ACTIVITY` (null clears), answers `SUBSCRIBE`, `UNSUBSCRIBE`, `CONNECTIONS_CALLBACK` and the rest politely. An activity lives as long as its socket and the peer process (pid from `SO_PEERCRED`, not the pid the app claims, because flatpak apps have their own pid namespace).
- `RpcState`: merged activity list written atomically (tmp file + rename) to `/srv/cinder/rpc/activity.json` every change (at most once a second) and every 15 s as a heartbeat. A file older than 45 s counts as "bridge down".
- `src/Cinder.Core/Rpc/RpcPresence.cs` (in the bot): every 15 s reads the file, takes the freshest live activity, looks up the app name (`GET https://discord.com/api/v10/applications/<client_id>/rpc`, cached), filters the text, and sets her presence as `playing <app>` with `details · state` as state and the start time. No activity: falls back to `Steam.NowPlaying` (Steam game, `Roblox` with the place as state, `Minecraft` with the server as state). Nothing: her saved status comes back. `SelfStatus` waits while this is active. Skipped during training and for 30 minutes after a hand-set status.
- Presence with state and timestamps is sent by reflecting into Discord.Net's gateway call (`RichPresence.cs`); if that fails the plain `Playing <app>` is still set.
- Switch: `rpc_on` (default on), `/cinderplay rpc on|off|status`, checkbox on the dashboard Games card.

## Install (nothing is installed until you run this)

    sudo scripts/rpc-setup.sh --check
    sudo scripts/rpc-setup.sh --apply
    sudo scripts/rpc-setup.sh --rollback

`--apply` makes `/srv/cinder/rpc` (cinder:ned, 2775), installs and starts `cinder-rpc.service` (User=cinder, cinder.slice, no IP network, unix sockets only), adds `--filesystem=xdg-run/discord-ipc-0` for Sober and Modrinth as user overrides in her flatpak dir, and sets `discord_rpc_enabled` to true in Sober's config. Backups go to `/srv/cinder/backup/rpc-<time>`. Apps only see the socket when they start after the service is up.

## Risks

- Apps believe a Discord client exists and send their activity to it (game, party size, sometimes a join secret, Sober's server region). Nothing leaves the box except through her bot presence, which only carries the app name, details and state after the text filter. Join buttons stay off in Sober.
- Roblox server names are user text: anything that fails the filter is dropped and just the game name shows.
- Presence updates are limited to one per 15 s; a Discord reconnect resets the state and time to the plain `Playing <app>` until the activity changes.
