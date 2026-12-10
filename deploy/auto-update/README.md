# Cinder auto-update

A pull-based updater. It runs on the owner's agent VM as a systemd user timer every 5 minutes,
picks up the newest GitHub release of `cinderai/cinder` on its channel and rolls it out to the bot host over ssh.

It works this way round because GitHub-hosted runners can't reach the home network, and the bot
host shouldn't hold GitHub credentials. Only the agent VM talks to GitHub (through `gh`, which is
already logged in there), and only it talks to the bot host (through ssh).

## It is OFF, and that's on purpose

Everything here ships disabled:

- `env.example` has `AUTO_UPDATE_ENABLED=0` and the script exits right away unless the env file
  says `1`. `--dry-run` and `--status` still work while it is off, since they don't touch the server.
- `install.sh` copies the script and the unit files but does not enable or start the timer.
- the script refuses to run while `TARGET_SSH`, `TARGET_DIR`, `SERVICE` or `HEALTH_URL` still hold
  the placeholder values from `env.example`.

The reason: this GitHub repo is a **sanitized export** of the real bot. Real names, domains, IDs,
hosts and paths were replaced with placeholders (the owner is `ned`, domains are `example.com`,
IDs are fake). A build from this repo is not drop-in deployable on the real server until every
value that was stripped out is read from the environment or config on that server instead of
being baked into the code. Rolling it out blindly could start a bot with placeholder settings.

## Check all of this before turning it on

1. **Sanitized values.** Diff a release build against what runs on the server today. Everything
   that differs because of the export (owner name, guild/channel/user IDs, domains, paths, model
   names) must come from `cinder.env` or files in `data/` on the server, not from the code.
2. **What the tarball has.** `cinder-linux-x64.tar.gz` is only `dotnet publish` of `Cinder.Host`.
   It has no `ui/`, `persona.md`, `appearance.md`, `look*.txt` or `desktop_apps.json`, which
   `scripts/build.sh` copies in from cinder-ui. `EXCLUDES` keeps the server's copies, so they are
   never deleted, but UI changes never arrive through this updater either.
3. **EXCLUDES.** Make sure every file and folder in the server's publish folder that is not part
   of the build is listed (data, env files, logs, anything else the bot writes there). rsync runs
   with `--delete`, so a missing exclude means that file gets deleted.
4. **Busy checks.** `BUSY_CHECK_n` is `url|jq expression`. The update only goes ahead when every
   expression prints exactly `false`. Anything else (`true`, `null`, an error, no answer, a login
   page) counts as busy and the update waits for the next tick. Point them at the real dashboard
   JSON for training and the game lease, run each one by hand against the real
   authenticated response, and write them so a missing key gives something other than `false`
   (the examples use `if has(...) then ... else "unknown" end` for that). Auth for the dashboard
   goes in `HTTP_HEADER` in the env file, never in the repo.
5. **ssh and sudo.** The agent VM needs key-based ssh to `TARGET_SSH`, and that user needs
   passwordless sudo for exactly `systemctl restart <SERVICE>` (the script uses `sudo -n`). The bot
   host needs `rsync` and `curl`.
6. **Health.** `HEALTH_URL` must answer 2xx only when the bot is really up. The script waits up to
   `HEALTH_TIMEOUT` seconds (60) for `systemctl is-active` and that URL, and rolls back if not.
7. **Linger.** User timers only run while the user is logged in unless lingering is on:
   `loginctl enable-linger $USER`.
8. **Dry run.** `cinder-auto-update --dry-run` with the real env file must show the right host,
   folder and service.

## Channel

`CHANNEL` in the env file picks which release stream it follows:

| `CHANNEL` | follows | release tags | what it means |
|---|---|---|---|
| `stable` (default) | `main` | `main-<sha>`, the latest release | the one to run |
| `beta` | `beta` | `beta-<sha>` prereleases | testing, should work |
| `dev` | `dev` | `dev-<sha>` prereleases | newest, may break |

For beta and dev it takes the newest non-draft prerelease whose tag starts with the channel name
and checks that the commit is on that branch. Anything else in `CHANNEL` stops the script.
Switching from dev or beta back to stable can roll the bot back to an older build, since the
newest main release is usually behind the other two. Only the newest 3 prereleases per channel
are kept on GitHub, so a dev or beta build that failed and was rolled back can disappear from the
release list; the `failed` file still blocks it.

## What a run does

1. Exits unless `AUTO_UPDATE_ENABLED=1`. Takes a lock (`flock`), so runs never overlap.
2. Reads the latest release of `REPO` for `CHANNEL`. The tag must look like `main-<sha>` (or
   `beta-<sha>` / `dev-<sha>`). Stops if it is the one
   in `~/.local/state/cinder-auto-update/last`, or the one in `failed` (a build that was rolled
   back is not retried until a newer release appears or `failed` is deleted).
3. Checks the commit is on the channel's branch (`main`, `beta` or `dev`) and that `build-and-test`, `format-and-scan` and `large-files`
   all succeeded on it.
4. Downloads the tarball and its `.sha256`, verifies the hash, unpacks it and checks there is a
   `cinder` executable.
5. Runs the busy checks. Busy or unsure: logs it and waits for the next tick. It never restarts
   in the middle of a picture batch, a training run or a game.
6. Copies the current folder to `<TARGET_DIR>.prev` and rsyncs the new build over it, both with
   `EXCLUDES`.
7. Restarts the service with `sudo -n systemctl restart` and waits for it to be active and healthy.
8. If that fails, copies `.prev` back, restarts again and marks the tag as failed.
9. Logs every step to `~/.local/state/cinder-auto-update/update.log` (rotated at `LOG_MAX_BYTES`,
   `LOG_KEEP` old files) and, for deploys, rollbacks and failures, calls `NOTIFY_CMD "<one line>"`
   if it is set.

## Commands

```
cinder-auto-update            normal run (what the timer does)
cinder-auto-update --dry-run  shows what it would deploy, touches nothing, no ssh
cinder-auto-update --status   enabled flag, channel, last and failed tags, latest release, CI, timer, log
```

## Install

```
deploy/auto-update/install.sh
```

That puts the script in `~/.local/bin/cinder-auto-update`, the units in
`~/.config/systemd/user/`, and `env.example` as `~/.config/cinder-auto-update/env` (mode 600) if
there isn't one yet. Then go through the list above, set `AUTO_UPDATE_ENABLED=1`, and:

```
systemctl --user enable --now cinder-auto-update.timer
```

To stop it: `systemctl --user disable --now cinder-auto-update.timer`, or set
`AUTO_UPDATE_ENABLED=0`.

## Tests

`deploy/auto-update/test.sh` runs the script against fakes (`gh`, `ssh`, `sudo`, `systemctl`,
`curl`) in a temp folder: disabled, dry run, placeholders, red CI, not on main, busy, unreachable
busy check, deploy, excludes, rollback, bad hash, lock, and the beta/dev channels (newest
prerelease of the right channel, branch check, unknown channel, no release yet). CI runs it with shellcheck.
