# Conversation awareness

How she keeps track of who's talking to who. It's all plain code, no model call, in `src/Cinder.Core/Brain/Aware.cs`.

## State block (notes, every turn)

`Aware.State` works out a few short lines from the recent messages and adds them to the notes:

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
- `open question`: the last `?` message before this one that got no answer. That means she didn't answer, nobody else wrote a 5+ word non-question, and the trigger isn't a reply to it. It's dropped after 5 minutes.
- `topic`: top 3 content words of the last 6 messages.
- `in call`: voice only, from `Voice.Members`.

## Transcript

`BuildTurns` marks replies as `mia -> bob: text`. `Memory.NoteReply` keeps the reply links in memory only, so there's no schema change and they're gone after a restart. Messages in a row from one person get merged into `a / b`. A line is capped at 280 chars, a merged run at 600. Her own lines stay `assistant` turns.

## Stay out of two-person talk

`Aware.Hold` runs in text channels before she decides whether to chime in. It only keeps her quiet if nobody addressed her (no mention, reply to her, name, DM, owner or follow-up window), someone else was talking in the last 60 s, and either this message replies to or names a third person or it's two people going back and forth without her. A question to the whole room with no "you" in it still goes to the normal decider. The log says why (`staying out of it: ...`).

## Guards on what she says

`Tools.CheckSend` also rejects filler (`Aware.Filler`), meaning short lines like "what's next", "let's go" or "you ready" that don't share a single content word with the last 6 messages. Greetings, name-only pings, safety/venting triggers and lenient rescue sends always go through.

`Tools.CheckFresh` runs `Aware.Unsupported` against `RunContext.Outcomes`, which is every tool result of the turn (`Tools.Dispatch` records them). If she says she joined, opened, sent, forgot, remembered, drew or changed something and there's no matching tool call, or it only failed ("nothing matched", "error:"), the message bounces with the real result so she has to own up to it.

## Context budget and marks

`Config.ContextTokens` (env `CONTEXT_TOKENS`, default 8192) is the limit she gets told about. `CinderCore.FitContext` estimates the system prompt (persona, rules, notes) plus the chat turns with `ContextBudget` (chars / 3.6, injectable) and always adds one line to the notes: `context: ~X of Y tokens used (Z%), limit Y`.

At 70% or more it trims rows in this order:

1. tool chatter and duplicate lines
2. messages under 3 characters or with no letters
3. the oldest rows, squashed into one "N earlier messages between ... about ..., not shown" turn

The last 6 rows, the trigger, the reply target and pinned messages are never trimmed. When it's that full it also adds the drop_messages / keep_messages hint, tags chat lines with `[message id]` and offers both tools for that turn.

`keep_messages` and `drop_messages` write to the `context_marks` table, which only gets created on the first write, never by a read. Dropping only hides a message from her prompt. Storage, the dashboard and training exports still have it.

Pins show up as a block in the notes. There are at most 8 per channel (the oldest gets replaced) and they last 48 hours. Both tools are also offered when the trigger mentions pin / spam / context / keep or forget this message (`Tools.CurateAsk`).

## Eval and training

`tests/data/gen_toolcalls.py` has `aware` and `honest` categories. All of those cases are info only. `expect` can have `say` and `not` regexes. The training scenarios are `s_aware_*` in `cinder-ui/train_aware.py`, registered at the bottom of `train_data.py`.
