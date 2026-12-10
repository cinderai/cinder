# sim

Owner-only way to send Cinder a message as the owner and watch what she does.

POST /api/sim {text, mode: dm|voice, wait: secs} (same guards as every dashboard POST: key, CSRF, X-Cinder-Ask).
Runs the real CinderCore.Handle as the owner (AuthorId = OwnerId, name the owner). dm opens the owner's real DM channel,
so her reply really lands there. voice sends it as spoken; she only talks out loud if she is in a call.
Text 1-1000 chars, 12 per minute, wait 0-300s (default 90). Logged as `sim: <text>`.

Returns {id, done, elapsed, result, error, replies[], tools[{name,args,result,failed,ms}]}.
Still working after the wait: GET /api/sim?id=<id> (no id = list of runs). Last 20 runs kept in memory.

From your workstation: scripts/simsay.sh [--voice] [--wait secs] "text"
