# sim

Lets you (owner only) send Cinder a message as yourself and watch what she does.

POST /api/sim {text, mode: dm|voice, wait: secs}, with the same guards as every dashboard POST (key, CSRF, X-Cinder-Ask).
It runs the real CinderCore.Handle as the owner (AuthorId = OwnerId, name set to the owner's). dm opens your real DM channel,
so her reply really lands there. voice sends it as if you spoke it, and she only talks out loud if she's in a call.
Text is 1-1000 chars, 12 per minute, wait 0-300s (default 90). Logged as `sim: <text>`.

Returns {id, done, elapsed, result, error, replies[], tools[{name,args,result,failed,ms}]}.
If it's still working after the wait: GET /api/sim?id=<id> (no id = list of runs). The last 20 runs are kept in memory.

From your workstation: scripts/simsay.sh [--voice] [--wait secs] "text"
