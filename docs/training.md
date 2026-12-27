# Training schedule

With auto on, she starts retraining by herself once there's been enough time since the last attempt and enough new messages, it's inside her quiet window and a calm hour, nobody has talked to her for 20 minutes, nobody is in voice, the picture queue is empty, there's no game and no maintenance flag.

## Start at a set time

`POST /api/train/settings` (owner only):

- `{"at": "01:00"}` next 1:00 AM in ACTIVITY_TZ, once (without it, BOT_TIMEZONE, then America/Chicago)
- `{"at": "01:00", "daily": true}` every day at that time
- `{"at": "2026-12-07T01:00"}` one local date and time
- `{"daily": false}` change repeat on the stored time
- `{"at": null}` clear it

Once the set time has passed it ignores min hours, min messages, the quiet window, the calm hour and the auto switch. It still waits if training is already running, the maintenance flag is up, there's a game or screen share, someone talked to her in the last 20 minutes, someone is in voice, the picture queue is busy or the GPU is held.

A blocked start retries every tick and gives up six hours after the set time (it gets logged). A daily one then rolls to tomorrow and a one-shot is cleared. When a run does start, a one-shot is cleared and a daily one moves to the next day.

`GET /api/training` and `/api/train/activity` return `train_at`, `train_at_daily` and `next_start_text`. Without a set time nothing changes.

## Safety net around promotion

A new model has to get through all of this to stay live. If any step fails, the previous active model is left alone.

1. Preflight, run from the dashboard before any GPU time is spent. The helper scripts have to import (`python -I -c 'import train_lora, train_scales, train_merge, train_recipe'` with the code folder on `sys.path`), and it checks the base model folder, free disk and free VRAM once her models are unloaded. Examples are counted on a background thread with its own read connection so the bot, dashboard and voice don't freeze.
2. Dry run, inside the `train_gate run` process before training. It parses the `TRAIN_DRY=1` output and aborts (exit 5, "preflight failed") if the stratified set has fewer than 300 examples, fewer than 60 tools are covered, the estimate is over 90 minutes or more than 2% of the tool rows are too long. `TRAIN_PREFLIGHT=0` turns it off. Building examples (`TrainExport`, `TrainClean`, `TrainTools.Real`) goes through `TrainWork` on a worker thread, which prints a progress line every 15 s.
3. Gate. A refusal/repeat/empty eval plus the tool check (108 cases, 33 of them info only, which don't count toward the score). If `train_scales.py` crashes the run fails, it doesn't just merge at full strength.
4. Cleanup. After every promotion or rollback, any model that isn't the active chat model or the vision model gets `keep_alive: 0`, then `/api/ps` is read again and logged. That frees VRAM the old base model would otherwise sit on.
5. Live smoke test (`SmokeTest.cs`, `DashSmoke.cs`). About 20 scripted checks go through the real agent pipeline, as the owner, on a sandbox DM channel. Nothing reaches Discord: a capture surface takes her replies, `set_status` and `think_deeper` are stubbed, `remember`/`forget_fact` use a unique marker fact, her mood gets put back and the sandbox messages are deleted afterwards.

   It checks text replies, `set_status`, `remember`, `forget_fact`, `think_deeper`, `set_mood`, not reciting her prompt, an honest "nothing found", arithmetic and trivia, no leading "aight", no empty replies and no leaks. A failed check is retried once. The quiet-between-two-people check is still listed as skipped, `DashSmoke` doesn't turn it on. Only `reply_to`, `send_message`, `react`, `remember`, `forget_fact`, `recall`, `set_mood` and `set_expression` run for real, every other tool just gets "nothing changed". Tool-only checks are allowed to stay quiet.

   It rolls back automatically on a pass rate under 75 %, a leak of tags, tool syntax or her rule lines, a tool call with bad arguments, or two empty replies in the chat/math/trivia checks. Phrases like "system prompt" only fail that one check. A rollback unloads the failed model, logs `rolled back: <reasons>` and DMs the owner. The result goes under `smoke` in `data/adapters/state.json` and shows up in `GET /api/training`.

   `POST /api/training/smoke` runs it on demand against the active model in the background (`{"rollback": true}` also rolls back on failure).
6. On top of all that a 24 hour watchdog keeps running.

## Run logs

Every run's full stdout goes to `data/adapters/runs/<stamp>.log` (the last 10 are kept) and to `last-run.log`. `GET /api/training` returns `logs: [names]` and `GET /api/training/log?name=<name>` returns the text, capped at 200 KB.

## Nightly retrain

`POST /api/train/settings {"nightly": true}` sets a daily 01:00 start in that same timezone plus the nightly flag, and `{"nightly": false}` clears both.

At 01:00 she retrains from the base model with the newest data. The adapter is always trained on `TRAIN_BASE_PATH`, never on top of the active one. The 48 h and message thresholds don't apply, but she still waits for her usual quiet: nobody talked to her in 20 minutes, nobody in voice, picture queue empty, no game, no maintenance flag. After that it's preflight, train, gate, promote only on a pass, cleanup, smoke test, and automatic rollback if that fails.

If the start is blocked it retries every tick until 06:00 (local, DST safe), then gives up for the day, writes the summary with the last blocker and DMs the owner. After a run you get a one paragraph summary (what ran, tool score before and after, smoke score, active model). It's written to `nightly_summary` in `state.json`, returned by `GET /api/training` and DMed to the owner. A failure at any stage is summarised the same way and the old model stays.
