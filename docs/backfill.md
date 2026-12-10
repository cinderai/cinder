# Backfill of old server messages

A background job inside the running bot that reads the whole history of the guild in ALLOWED_GUILD_ID and stores it in the messages table, so training can use it.

Start it (owner dashboard only, same key + CSRF as every other POST):

    POST /api/backfill {"action":"start"}      add "force":true to ignore saved progress
    POST /api/backfill {"action":"stop"}
    POST /api/backfill {"action":"status"}     or GET /api/backfill

- Walks every text/news channel she can view with Read Message History, cached threads and up to 100 archived public threads per channel, newest to oldest, 100 per page, at most about 4 pages a second.
- Reuses the live gateway client, only REST history calls. Waits while a voice call or a picture job is running.
- Progress per channel lives in gate_state (`backfill:ch:<id>` = oldest id reached, done flag). Restarts resume if the job was running (`backfill:want`, resumes 60s after ready). Finished channels are never fetched again unless forced.
- Rows are inserted with their original timestamp and message_id, skipping empty and system messages and any message_id already stored. One transaction per page, together with the progress save.
- Backfilled rows get NEGATIVE ids. Everything that orders by id (the reflector, "fresh" counts) ignores them, everything that orders by ts (training export, context) sees them in order.
- Usage/activity stats are only bumped by live handling, so they never move. Training counts rows by ts > last training and opted-in author exactly like live rows, so old rows never inflate it. Consent is not checked at insert; training still filters on consent.
- The live logger does not exclude age-restricted channels, so the backfill does not either.
- Failures retry 3 times (5s, 20s, 60s); a channel that still fails is skipped and retried on the next start; 4 failed channels in a row stop the job with a reason. Logs only show channel names and counts, never message text.
