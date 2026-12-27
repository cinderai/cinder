# Eyes

This lets her keep half an eye on her own screen (and extra cameras, if you add some) through the small local vision model, without it costing much.

## When it runs

It only looks while there's something to watch:

- a game session is running (`Steam.Playing`)
- her desktop is live in the activity with viewers (`ScreenShare.Stage` HerOn and Viewers > 0)
- she used her desktop in the last 90 seconds (any `Desktop.Shot`, so tasks and "look at your screen" asks)

Otherwise it does nothing. It also skips (no grab, no vision call) while the GPU is held, an image job is running, a model is loading, the maintenance file exists (training), vision would have to evict another model, the owner has Take control, a login window is open, or a window on the activity block list is open.

Blocked frames are never described or kept, and whatever it already remembered from that source gets dropped. The dashboard owns the window check, so until it has started the desktop counts as blocked.

## How it samples

Every tick grabs one frame, shrinks it to a 24x14 grayscale thumbnail and compares that with the last look.

- picture barely changed: no vision call, the interval grows x1.5 up to 15 s, and it still takes a fresh look once a minute
- big change (25 percent): interval halves, minimum 1.5 s
- otherwise: the base interval
- vision slower than 10 s, a timeout (20 s) or an error: backoff doubles up to x16, interval capped at 30 s; fast answers halve it again
- only one vision call at a time, extra frames are dropped and never queued

A look asks for a short JSON (app, doing, state menu/popup/loading/playing/dead/other, notable, danger, adult, secrets). The answer isn't trusted: it gets parsed defensively, flattened, scrubbed (emails, long ids, numbers, secrets) and cut to length. If adult or secrets is true, or there are adult/minor words, all that's kept is a "can't describe it" line.

## Memory, notes, events

The last 12 observations stay in memory and nowhere else. `Eyes.Note()` adds a note of at most 500 characters ("on my screen now (3 s ago): ...; before: ...; changed since the last look") to `BuildNotes`, wrapped as untrusted screen text. That only happens while Eyes is active and the newest observation is under 90 s old, so it adds nothing to other turns.

`Eyes.Fresh()` returns an observation under 5 s old. `steam.Describe` uses it so the game loop doesn't pay for a second vision call.

`OnEvent(handler)` and `Detect(detector)` are how you hook into events. The built in ones are `popup`, `loading_done`, `menu`, `dead` and `danger`, each with a 30 s cooldown. There's also an optional `Nudge` delegate for `popup`, `dead`, `loading_done` and `danger`, at most every 90 s and only when `Quiet()` says she isn't mid-reply. Host doesn't bind Nudge yet.

## Sources

`EYES_SOURCES` is a comma list, default `desktop`:

- `desktop` her display (SCREEN_DISPLAY)
- `cam:/dev/video0` a v4l2 webcam through ffmpeg
- `cam:http://host/snapshot.jpg`, `cam:rtsp://host/stream` one frame through ffmpeg (no user:pass in the url, at most 4 sources)

Sources take turns, one per tick. The block list only applies to the desktop. She can't receive other people's Discord cameras or streams, so these are just extra feeds. Nothing listens on the network.

## Config

- `EYES_INTERVAL` base seconds between looks, default 4 (1 to 30)
- `EYES_SOURCES` see above
- `VISION_MODEL` must be set, otherwise Eyes is not created

For status, check the watch board json (`/api/watch`, key `eyes`). It has active, target, interval, latency, looks, frames, error, last observation, skipped reasons and sources. Log lines start with `eyes:`, at most one per 30 s.
