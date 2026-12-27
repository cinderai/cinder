# Output filter

Everything she says goes through this before it gets to Discord. If a line trips it, it doesn't get sent and she posts the single word `filtered` instead (says it, in voice). She does that at most once every 20 seconds per channel and otherwise just stays quiet.

The blocked text never gets repeated anywhere. Logs have the category and a 10 character hash, memory gets nothing, and the dashboard keeps only the first 12 characters, masked, for the last 50 events.

Where it runs:

On the tool path (`send_message`, `reply_to`) it runs after the other gates like `CheckFresh`. A hard category sends the word and hands the brain the tool result `your reply was filtered (category), it was not sent`. A soft one (spam, invites_links, custom) gets one nudge to rephrase first, then gets filtered. If a turn keeps tripping it, she goes silent after the first word.

There's also a backstop inside `DiscordSurface.Send` / `Say`, so anything that skips the tools is covered too: plain replies, initiative lines, DMs and posts to other channels, Roblox announcements and the dashboard Send box. That one throws `FilteredException`.

The literal word `filtered` is exempt.

## Layers

1. Presets. Plain pattern matching, always enforced. The defaults are in `data/filter/presets.json` (embedded in the build) and extra slur patterns in `data/filter/slurs.txt`.
2. A small AI classifier if you want one. It only sees lines that got past the presets and have 5 or more words.

Only the categories below get filtered. She can still flirt, swear and make dark jokes. The SafetyTerms gates are separate from this.

## Presets

| id | kind | default |
|---|---|---|
| slurs | hard, built-in matcher plus `slurs.txt` | on |
| doxxing | hard: emails, phones, addresses, IPs, token shapes | on |
| self_harm_encouragement | hard | on |
| minors_sexual | hard, sexual wording together with `SafetyTerms.Minor` | always on, cannot be disabled |
| mass_ping | hard: @everyone, @here, role pings | on |
| invites_links | soft: invites and any link | off |
| spam | soft: character, word and phrase floods | on |
| custom | soft: owner list, case-insensitive, whole-word option | on |

The toggles, custom list, whole-word flag, AI switch and model name are on the dashboard (Server tab, "Output filter") and get saved to `<data dir>/filter_settings.json`. `FILTER_DISABLE=spam,doxxing` in the environment switches normal presets off at start. Nothing turns off `minors_sexual`, not that variable, the settings file or the dashboard.

### Adding your own

Put `<data dir>/filter_presets.json` next to the database:

```json
{"presets": [
  {"id": "homework", "label": "Homework talk", "soft": true, "patterns": ["\\bhomework\\b"], "words": ["essay due"]},
  {"id": "spam", "extra_words": ["lorem ipsum"], "extra_patterns": ["(?i)free\\s+nitro"]}
]}
```

A new id makes a new preset, on by default, and you can toggle it on the dashboard. An existing id gets your patterns and words added to it, except locked presets, which can't be changed. `patterns` are .NET regexes (case-insensitive, 150 ms match limit, broken ones are skipped) and `words` match whole words. Extra slur patterns go in `<data dir>/filter_slurs.txt`, one regex per line. Restart to reload.

## AI stage

It's off until you give it a model name, either `FILTER_MODEL=` in `cinder.env` or the model box on the dashboard (the dashboard wins). The master switch only turns off this stage, the presets stay on.

It calls Ollama on `OLLAMA_URL` with a strict JSON prompt, `{"ok":bool,"category":string}`, temperature 0 and 24 tokens. There's a 2.5 second hard timeout, one call at a time, and a cache of 500 verdicts by text hash (timeouts and errors aren't cached).

It fails open. If the model is down, slow or answering garbage, a GPU model is loading or a game lease is active, the line goes through and only the presets apply. It never calls `gpu.Ensure`. When the model does block something it counts as a hard category called `ai_<label>`.

Any 0.5B to 1.5B instruct model small enough to stay loaded will do, like `qwen2.5:0.5b` or `qwen2.5:1.5b`. A second Ollama model can push the chat model out of VRAM, so pick one that fits next to it.

### Measuring it

```
python3 tools/filter-eval/eval.py qwen2.5:1.5b
python3 tools/filter-eval/eval.py qwen2.5:1.5b --data my.jsonl
```

`tools/filter-eval/sample.jsonl` is a tiny neutral sample with one JSON object per line: `{"text": "...", "ok": true|false, "category": "none|hate|harassment|threat|self_harm|doxxing|sexual_minors|scam"}`. You get accuracy, recall, the false block rate and latency. The prompt in `eval.py` has to match `OllamaFilterModel.Rules`.

### Fine-tuning later

There's no training code for this in here, but if you want your own model:

1. Collect a few thousand labeled lines in the sample format. Balance them and put in plenty of normal banter and rude chat labeled ok, false blocks are what hurts most.
2. Turn each row into a chat example with the system prompt from `Rules`, the text as the user turn and `{"ok":..,"category":..}` as the assistant turn.
3. Fine-tune a 0.5B to 1.5B instruct model with LoRA, merge it and import it into Ollama.
4. Set `FILTER_MODEL` to its name and run `eval.py` again against a held-out file.
