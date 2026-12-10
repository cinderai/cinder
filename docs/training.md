# Training schedule

Auto retrain starts on its own when all of these hold: auto is on, enough hours since the last attempt, enough new messages, inside her quiet window, a calm hour, nobody talked to her for 20 minutes, nobody in voice, the picture queue is empty, no game and no maintenance flag.

## Start at a set time

`POST /api/train/settings` (owner only):

- `{"at": "01:00"}` next 1:00 AM in America/Chicago (ACTIVITY_TZ), once
- `{"at": "01:00", "daily": true}` every day at that time
- `{"at": "2026-12-07T01:00"}` one local date and time
- `{"daily": false}` change repeat on the stored time
- `{"at": null}` clear it

Once the time has passed, min hours, min messages, the quiet window, the calm hour and the auto switch no longer block the start. Training already running, the maintenance flag, a game or screen share, someone talking to her in the last 20 minutes, someone in voice, a busy picture queue and a held GPU still do. A blocked start retries every tick. Six hours after the set time it gives up (logged); a daily one rolls to tomorrow, a one-shot is cleared. A started run clears a one-shot and moves a daily one to the next day.

`GET /api/training` and `/api/train/activity` return `train_at`, `train_at_daily` and `next_start_text`. Without a set time nothing changes.

## Safety net around promotion

A model only stays live if it survives all of this. Every step leaves the previous active model alone when it fails.

1. Preflight (dashboard, before any GPU time): the helper scripts must import (`python -I -c 'import train_lora, train_scales, train_merge, train_recipe'` with the code folder on `sys.path`), the base model folder, free disk and free VRAM after her models were unloaded. Counting examples runs on a background thread with its own read connection, so the bot, dashboard and voice stay responsive.
2. Dry run (inside the `train_gate run` process, before training): `TRAIN_DRY=1` output is parsed. The run aborts (exit 5, "preflight failed") when the stratified set has fewer than 300 examples, fewer than 60 tools are covered, the estimate is over 90 minutes, or any tool row is too long. `TRAIN_PREFLIGHT=0` turns the dry run off. Building examples (`TrainExport`, `TrainClean`, `TrainTools.Real`) goes through `TrainWork`, which runs it on a worker thread and prints a progress line every 15 s.
3. Gate: refusal/repeat/empty eval plus the 82-case tool check, as before. If `train_scales.py` crashes the run now fails instead of merging at full strength.
4. Hygiene: after every promotion or rollback every model that is not the active chat model or the vision model gets `keep_alive: 0`, then `/api/ps` is read again and logged. This frees the VRAM the old base model used to keep.
5. Live smoke test (`SmokeTest.cs`, `DashSmoke.cs`): about 20 scripted checks go through the real agent pipeline on a sandbox DM channel as the owner. Nothing reaches Discord: a capture surface takes her replies, `set_status` and `think_deeper` are stubbed, `remember`/`forget_fact` use a unique marker fact, her mood is restored and the sandbox messages are deleted afterwards. Checks: text replies, `set_status`, `remember`, `forget_fact`, `think_deeper`, `set_mood`, not reciting her prompt, honest "nothing found", arithmetic and trivia, no leading "aight", no empty replies, no leaks. A failed check is retried once. The quiet-between-two-people check is listed as skipped until conversation awareness exists. Only tools on an allow-list run for real (`reply_to`, `send_message`, `react`, `remember`, `forget_fact`, `recall`, `set_mood`, `set_expression`); every other tool gets a neutral "nothing changed". Tool-only checks may stay quiet. Pass rate under 85 %, a leak of tags, tool syntax or her rule lines, a tool call with bad arguments, or two empty replies in the chat/math/trivia checks means automatic rollback (phrases like "system prompt" only fail that one check), unloading the failed model, `rolled back: <reasons>` in the logs and a DM to the owner. The result is stored under `smoke` in `data/adapters/state.json` and shown in `GET /api/training`.
   `POST /api/training/smoke` runs it on demand against the active model in the background (`{"rollback": true}` also rolls back on failure).
6. The 24 hour watchdog stays on top of that.

## Run logs

The full stdout of every run goes to `data/adapters/runs/<stamp>.log` (last 10 kept) as well as `last-run.log`. `GET /api/training` returns `logs: [names]`, `GET /api/training/log?name=<name>` returns the text (capped at 200 KB).

## Nightly retrain

`POST /api/train/settings {"nightly": true}` sets a daily 01:00 start in ACTIVITY_TZ (America/Chicago) and the nightly flag; `{"nightly": false}` clears both. At 01:00 she retrains from the base model with the newest data (the adapter is always trained on `TRAIN_BASE_PATH`, never on top of the active adapter), ignoring the 48 h and message thresholds, but still waiting for her usual quiet (nobody talked to her in 20 minutes, nobody in voice, picture queue empty, no game, no maintenance flag). Then preflight, train, gate, promote only on pass, hygiene, smoke test, automatic rollback on failure. If the start is blocked it retries every tick until 06:00, then gives up for the day (06:00 local, DST safe), writes the summary with the last blocker and DMs the owner. Afterwards a one paragraph summary (what ran, tool score before and after, smoke score, active model) is written to `nightly_summary` in `state.json`, returned by `GET /api/training` and sent as a DM to the owner. A failure at any stage is summarised the same way and the old model stays.
