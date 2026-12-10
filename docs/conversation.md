# Conversation awareness

Everything here is deterministic, no model call. Code: `src/Cinder.Core/Brain/Aware.cs`.

## State block (notes, every turn)

`Aware.State` adds a few terse lines to the notes, worked out from the recent messages:

```
Conversation state (worked out from the chat):
talking: mia (20s), bob (45s) | now: mia -> bob (reply)
open question: bob "which map?" unanswered 50s
topic: map, nether
you last spoke 3m ago to mia. your last: "nether runs are pain" / "ok" (don't repeat)
in call: mia, bob
```

- `talking`: last 5 distinct speakers and how long ago each spoke.
- `now: author -> target (how)`: reply, mention, name, dm, or `the room`.
- `open question`: last `?` message before this one nobody answered (she did not answer, nobody else wrote a 5+ word non-question, the trigger is not a reply to it). Dropped after 5 minutes.
- `topic`: top 3 content words of the last 6 messages.
- `in call`: voice only, from `Voice.Members`.

## Transcript

`BuildTurns` marks replies as `mia -> bob: text` (reply links are kept in memory by `Memory.NoteReply`, no schema change, lost on restart), merges runs from the same speaker into `a / b`, and caps a line at 280 chars (a run at 600). Her own lines stay `assistant` turns.

## Stay out of two-person talk

`Aware.Hold` runs for text channels before the chime decision. Silent when she is not addressed (no mention, reply to her, name, DM, owner, follow-up window) and in the last 60 s someone else is talking and either this message replies to / names a third person, or it is a two-person back and forth she is not part of. A question without "you" aimed at the room still goes on to the normal decider. The reason is logged (`staying out of it: ...`).

## Guards on what she says

`Tools.CheckSend` also rejects filler (`Aware.Filler`): short lines like "what's next", "let's go", "you ready" that share no content word with the last 6 messages. Greetings, name-only pings, safety/venting triggers and lenient rescue sends are never blocked.

`Tools.CheckFresh` runs `Aware.Unsupported` against `RunContext.Outcomes` (every tool result of the turn, recorded in `Tools.Dispatch`). Claiming joined/opened/sent/forgot/remembered/drew/changed something with no matching tool call, or with only failed results ("nothing matched", "error:"), bounces with the real result so she has to report it.

## Context budget and marks

`Config.ContextTokens` (env `CONTEXT_TOKENS`, default 8192, the Ollama `num_ctx`) is the limit she is told about. `CinderCore.FitContext` estimates the system prompt (persona, rules, notes) plus the chat turns with `ContextBudget` (chars / 3.6, injectable) and always adds one line to the notes: `context: ~X of Y tokens used (Z%), limit Y`. At 70% or more it trims the rows in this order: tool chatter and duplicate lines, messages under 3 characters or without letters, then the oldest rows collapsed into one "N earlier messages between ... about ..., not shown" turn. The last 6 rows, the trigger, the reply target and pinned messages are never trimmed. It also appends the hint to drop_messages / keep_messages, tags chat lines with `[message id]` and offers the two tools for that turn.

`keep_messages` and `drop_messages` write to the lazily created `context_marks` table (never created by reads). Dropped messages are filtered out of her prompt only; storage, the dashboard and training exports are untouched. Pins: max 8 per channel, oldest replaced, 48 hours, shown as a block in the notes. The tools are also offered when the trigger mentions pin / spam / context / keep or forget this message (`Tools.CurateAsk`).

## Eval and training

`tests/data/gen_toolcalls.py` has categories `aware` and `honest` (silent ones are info only); `expect` may carry `say` and `not` regexes. Training scenarios live in `cinder/train_aware.py` (`s_aware_*`, registered from the last line of `train_data.py`).
