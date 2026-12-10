# Eyes

Continuous, cheap visual awareness of her own screen (and optional extra cameras) through the small local vision model. Nothing here is deployed.

## When it runs

Eyes only samples while there is a watch target:

- a game session is running (`Steam.Playing`)
- her desktop is live in the activity with viewers (`ScreenShare.Stage` HerOn and Viewers > 0)
- she used her desktop in the last 90 seconds (any `Desktop.Shot`, so tasks and "look at your screen" asks)

It is inert when none of that is true, and always skips (no grab, no vision call) while: the GPU is held, an image job runs, a model is loading, the maintenance file exists (training), vision would need to evict another model, the owner has Take control, a login window is open, or a window on the activity block list is open. Blocked frames are neither described nor kept, and anything already remembered from that source is dropped. Until the dashboard has started (it owns the window check) the desktop is treated as blocked.

## How it samples

Each tick grabs one frame, makes a 24x14 grayscale thumbnail and compares it to the one from the last look.

- picture barely changed: no vision call, the interval grows x1.5 up to 15 s, a refresh look still happens once a minute
- big change (25 percent): interval halves, minimum 1.5 s
- otherwise: the base interval
- vision slower than 10 s, a timeout (20 s) or an error: backoff doubles up to x16, interval capped at 30 s; fast answers halve it again
- one vision call at a time, frames are dropped, never queued

Each look asks for a short JSON (app, doing, state menu/popup/loading/playing/dead/other, notable, danger, adult, secrets). It is parsed defensively, flattened, scrubbed (emails, long ids, numbers, secrets) and length capped. adult or secrets true, or adult/minor words, keep only a "can't describe it" line.

## Memory, notes, events

Last 12 observations are kept in memory only. `Eyes.Note()` adds a note of at most 500 characters ("on my screen now (3 s ago): ...; before: ...; changed since the last look"), wrapped as untrusted screen text, to `BuildNotes` only while Eyes is active and the newest observation is under 90 s old. With Eyes inactive nothing is added, so other turns are unchanged.

`Eyes.Fresh()` returns an observation under 5 s old; `steam.Describe` uses it so the game loop makes no second vision call.

Events: `OnEvent(handler)` and `Detect(detector)` form a registry. Built in: `popup`, `loading_done`, `menu`, `dead`, `danger`, each with a 30 s cooldown. An optional `Nudge` delegate runs for `popup`, `dead`, `loading_done`, `danger` at most every 90 s and only when `Quiet()` says she is not mid-reply. Nudge is not bound in Host yet.

## Sources

`EYES_SOURCES` is a comma list, default `desktop`:

- `desktop` her display (SCREEN_DISPLAY)
- `cam:/dev/video0` a v4l2 webcam through ffmpeg
- `cam:http://host/snapshot.jpg`, `cam:rtsp://host/stream` one frame through ffmpeg (no user:pass in the url, at most 4 sources)

Sources are sampled in turn, one per tick. Only the desktop is subject to the block list. Cinder cannot receive other people's Discord cameras or streams, so these are extra feeds only. Nothing listens on the network.

## Config

- `EYES_INTERVAL` base seconds between looks, default 4 (1 to 30)
- `EYES_SOURCES` see above
- `VISION_MODEL` must be set, otherwise Eyes is not created

Status is in the watch board json (`/api/watch`, key `eyes`): active, target, interval, latency, looks, frames, error, last observation, skipped reasons, sources. Log lines start with `eyes:` and are rate limited to one per 30 s.
