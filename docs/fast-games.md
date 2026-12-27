# Seeing properly and playing fast games

Everything below was measured on the software-rendered `:2` desktop, before the GPU one.

## What she can and cannot do

She can play slow and casual, like someone half watching: hold a direction, jump when a red block shows up, mine a block, eat when the food bar is low, strafe and shoot a big coloured target in a single-player game. A small controller runs 20 to 60 times a second without asking the LLM, and the LLM only steers it every few seconds.

She cannot:

- play competitively or aim like a bot. Her aim is a colour blob centroid with a gain, a dead zone, reaction time and jitter, and it's clumsy on purpose.
- read small text or tell enemies from scenery by shape. Triggers are colours, brightness, motion, a bar fill and small bitmaps, so each game needs a profile tuned by looking at real frames.
- see anything the capture doesn't show (a locked mouse pointer, games that draw outside the X screen, exclusive fullscreen).
- play anti-cheat, online PvP, MMO or mature games. The policy file still blocks those by default (`multiplayer` and `adult` off) and a profile doesn't override it. Don't turn that on for fast mode.
- be safe from Roblox or Steam ToS action. Automated input on Roblox or Steam can get an account banned, even with human-like jitter. It's your account to lose, so use a throwaway and start with offline single-player games.

## Seeing (perception)

Files: `src/Cinder.Core/Fast/Frames.cs`, `Pixels.cs`, `VisionQueue.cs`, `Perception.cs`, `Kit.cs`.

- One long-running `ffmpeg x11grab` (cursor not drawn) scales to 640x360 rgb24 and pipes raw frames to RAM. `FrameBuffer` keeps the latest frame and the one before it, each with a monotonic timestamp and a frame id. Tools ask for the freshest frame and get its age, and nothing older than the limit is ever served (`FRAME_STALE_MS`, default 1500 ms for looking, a profile's `stale_ms` for the reflex runner).
- Capture starts when something needs it (a play session, the dashboard, a look) and stops 20 s after the last reader. Default is 15 fps. A fast profile asks for its `capture_fps` (30 by default) and the capture restarts at that rate for the session.
- Guard: the buffer is cleared and refuses frames whenever `SteamGuard` is open (login window, Take control). The synchronous check (`IsOpen`) runs on every read and push, and the window-title check (`SteamGuard.Blocked()`) is polled once a second. A login frame is never served after the guard trips. Region grabs for OCR are refused too.
- Text first. A look gives you frame id and age, focused window, window list (wmctrl), what changed since the last look (percent and where), OCR of any regions asked for, and only then a vision description. Everything has an age on it ("frame 12, 0.4 s old", "scene (looked 2.1 s ago, took 1.8 s)").
- Dedupe uses a 64-bit difference hash of the frame. If the picture is within 6 bits of the last one she described and that's under 20 s old, the old description is reused ("same picture as 3.1 s ago") and the vision model isn't called.
- The vision queue runs one job at a time with priority (High for the director, Normal, Low), newest first inside a level. A new job with the same key replaces the waiting one and cancels a running one of equal or lower priority. Jobs whose frame is older than their limit get dropped before running. A slow describe never blocks a fresh one. The caller waits at most 12 s, then says her eyes are busy and quotes the last description with its age.
- Frames go to the vision model as JPEG, long edge 704 by default (`VISION_EDGE`).
- OCR runs tesseract on a region of interest grabbed at full resolution (`x11grab -video_size WxH -i :2+X,Y`), cached per region by the hash of that region of the live frame (reused up to 30 s while it stays within 2 bits).
- Health is on the dashboard Games card (`/api/steam` field `fast`): capture on/off, fps, age of the latest frame, dropped frames, blocked reason, vision p50 and p95 latency, queue depth, stale and replaced and failed counts, OCR runs and cache hits, reflex Hz, tick p95, mode, actions, throttled actions, pause reason, stop reason.

Config (env on the bot host): `CAPTURE_FPS` (15), `CAPTURE_W` (640, height follows 16:9), `FRAME_STALE_MS` (1500), `VISION_EDGE` (704), `GAME_PROFILES` (default `<data dir>/game_profiles`).

## Playing fast: two layers

Files: `Reflex.cs`, `Triggers.cs`, `Profile.cs`, `Director.cs`, `src/Cinder.Core/Steam/SteamFast.cs`.

1. Director (LLM, every 3.5 s) reads the text report plus the controller state (mode, intents, which triggers fire) and answers JSON like `{"mode":"play","intents":{"run":true},"risk":"low","say":""}`. It can only pick a mode or an intent the profile declares. `risk: "high"` jumps to the profile's `safe` mode (if it has one), which releases everything. Unknown names are ignored.
2. Reflex runner (C#, 20 to 60 Hz, no LLM) reads the newest frame each tick, evaluates the triggers, runs the current mode's rules and sends input through one persistent `xdotool -` process (one command per line, flushed, restarted if it dies).

Start it with `game_session` and `profile`, or from the dashboard. The profile's window title has to match the focused window at start. If it doesn't, or the profile is missing or invalid, the session still starts, just as the slow loop. Without `profile` you get the old slow loop (5 s steps) on the same perception.

### Profile format (`data/game_profiles/<name>.json`)

Unknown fields are an error. `GameProfiles.Load` validates everything, and if anything's off the profile isn't used and the session falls back to the slow loop.

- `name`, `kind`, `notes` (given to the director), `title` (regex on the focused window title, required), `hz` 5 to 60, `capture_fps` 5 to 30, `max_actions_per_sec` 1 to 30, `stale_ms`, `react_ms` [min,max] delay before a rule starts acting, `start_mode`.
- `keys`: friendly name to X key name. No combos, no super keys, no chat keys (the same checks as `desktop_key`, plus `Launchers.Chatty` for Roblox and Minecraft). The checks run at load and again when a key is sent.
- `triggers`, each with `type` and a normalized `roi` [x0,y0,x1,y1] (0..1, so the resolution does not matter):
  - `color`: share of pixels inside `lo`..`hi` RGB is between `min` and `max`.
  - `bright`: mean brightness `above` and/or `below` (0..255).
  - `motion`: share of pixels that changed against the previous frame is at least `min`.
  - `bar`: fill estimate by the longest run of matching columns from one end (`dir` right, left, up, down, small gaps allowed), compared with `above`/`below`. Not found means off, so a missing HUD never reads as an empty bar.
  - `blob`: centroid of matching pixels; gives dx, dy from the screen centre (-1..1). With `radius` it only counts when the blob is near the crosshair.
  - `template`: small bitmap (png, at most 64x64, path relative to the profile) matched by normalized difference at most `diff`.
- `intents`: switches the director may flip, with their default.
- `modes`: name to a list of rules. A rule has `when` (trigger or intent names, `!name` to negate, all must hold, empty means always), `do` (actions), `cooldown_ms`, and optionally `mode` to switch to when it fires.
- Actions: `hold` (key down while the rule holds), `tap` (press once, `hold_ms` range, once per activation or every `cooldown_ms`), `repeat` (tap every `every_ms` range), `mouse` (relative move `move` every `every_ms`), `aim` (move toward a blob trigger with `gain`, `max_px`, `deadzone`, `px_per_unit`), `mouse_hold` and `click` (`button`), `mode`.

The jitter that makes it human-like is a random reaction delay before a rule acts, random hold times and random repeat intervals.

### Safety

- Max actions per second comes from the profile (1 to 30). Extra presses are dropped and counted as throttled. Releases are never throttled.
- Every stop path releases every held key and mouse button: panic/stop word/DM/owner kill (`GameSession.Cancel` stops the runner), stale frame, wrong window, input failure, any exception, session end, `/cinderplay steam off`.
- If the frame is older than `stale_ms`, there's no frame, or the guard is open, all keys are released and input pauses. After 3 s of that it stops.
- The window title is polled at 4 Hz into a cache for the focus check. If the title doesn't match the profile regex, or the reading is older than 1 s, nothing is sent and everything is released. Stops after 3 s.
- The older session limits still hold (60 minutes, memory floor, GPU needed, game closed, login window).
- The login guard blocks capture itself, so triggers can't even see a login screen.

### Example profiles

- `runner.json`: platformer/obby. Holds `d`, taps space when the obstacle colour appears ahead or the ground goes dark.
- `fps.json`: slow single-player shooter. Searches by walking and turning, fights by aiming at a red blob, strafing, holding fire when the blob is near the crosshair, and backs off into `safe` on low health.
- `minecraft.json`: walks forward, mines the block in front, jumps ledges, eats (hotbar slot 4) when the food bar is low. The director decides walk, mine and turn.

The colour ranges and regions are guesses made without a real game on screen, so tune them with real frames before expecting anything useful. Copy them to `/srv/cinder/app/data/game_profiles/` (deploys exclude `data`).

## Measured on cinder-host (2026-12-06, load average 10 to 23, software-rendered :2, 1920x1080)

- Capture 640x360: 14.8 fps at a 15 fps target, 29.6 fps at 30. Frame age when read p50 33 ms and p95 62 ms at 15 fps; p50 16 ms and p95 32 ms at 30 fps. No dropped frames in 10 s.
- CPU: ffmpeg about 23 percent of one core at 15 fps and 43 percent at 30 fps (ps average over a short run), and the bot side 4.6 to 6.3 percent of a core.
- Per frame work: dhash 0.03 ms, change diff 0.26 ms, five triggers 0.4 ms, JPEG encode 5 to 6 ms (14 KB), reflex tick p95 under 0.5 ms at 60 Hz.
- Input: `xdotool -` runs each line as it arrives, about 6.7 ms from write to the key reaching X (p95 7.1 ms). A process per key is about 16 ms.
- End to end, from a screen colour change to the key press reaching X, on a throwaway Xvfb with the real runner and `xdotool -`: 30 fps capture p50 61 ms, p95 72 ms (25 of 25 seen, one 1.6 s outlier in the first trial), 15 fps capture p50 127 ms, p95 129 ms. So fast games want the 30 fps capture and 15 fps is fine for the slow loop.
- Vision latency wasn't measured. The GPU was at about 89 percent and the box is short on RAM, so I didn't load qwen2.5vl. The old watch feature logged two `ollama took longer than 90s` describe failures under load that day. The health readout fills in p50 and p95 once she looks.

`tools/Cinder.FastBench` reproduces the capture and latency numbers: `capture <display> <xauth> <seconds> <fps> <width>` and `latency <display> "" <trials> <fps> <width>` (the latency mode needs an X display where it may run `xsetroot` and `xev`, use a throwaway Xvfb, not her desktop).

## Not tested

- Anything on the GPU desktop (it wasn't applied). Capture and input on :2 were only tested on the llvmpipe desktop.
- Mouse look in a real game. `mousemove_relative` through XTEST might not drive a game that grabs the pointer, and the Minecraft and FPS profiles haven't been tried against the real games.
- Vision latency under real load, and the director loop with the real LLM.
- Sober/Roblox focus titles (the `title` regexes are guesses).
- The dashboard readout in a browser.
