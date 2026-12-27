# Backfill of old server messages

This reads the whole history of the server in ALLOWED_GUILD_ID and puts it in the messages table so training can use it. It runs in the background inside the bot.

Only the owner dashboard can start it, with the same key + CSRF as every other POST:

    POST /api/backfill {"action":"start"}      add "force":true to ignore saved progress
    POST /api/backfill {"action":"stop"}
    POST /api/backfill {"action":"status"}     or GET /api/backfill

- Goes through every text/news channel she can view with Read Message History, plus cached threads and up to 100 archived public threads per channel. Newest to oldest, 100 per page, about 4 pages a second at most.
- Uses the live gateway client and only makes REST history calls. It waits while there's a voice call or a picture job.
- Progress per channel is in gate_state (`backfill:ch:<id>` = oldest id reached, done flag). If it was running when the bot restarted it picks back up (`backfill:want`, 60s after ready). Finished channels are never fetched again unless you force it.
- Rows keep their original timestamp and message_id. Empty messages, system messages and ids that are already stored get skipped. Each page is one transaction, progress save included.
- Backfilled rows get NEGATIVE ids. The reflector, "fresh" counts and anything else ordered by id ignore them. Training export, context and anything else ordered by ts see them in the right place.
- Usage/activity stats only get bumped by live handling, so these don't move them. Training counts rows with ts > last training from opted-in authors, same as live rows, so old stuff doesn't inflate the count. Consent isn't checked on insert, training still filters on it.
- The live logger doesn't skip age-restricted channels, so neither does this.
- A failure gets retried 3 times (5s, 20s, 60s). If the channel still fails it's skipped until the next start, and 4 failed channels in a row stop the job with a reason. Logs only have channel names and counts, never message text.
