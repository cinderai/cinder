# Output filter

The last gate before anything she says reaches Discord. A line that trips it is not sent. She posts the single word `filtered` instead (spoken in voice), at most once every 20 seconds per channel, otherwise she stays silent. The blocked text is never repeated: logs carry the category and a 10 character hash, memory gets nothing, and the dashboard keeps only the first 12 characters of the last 50 events, masked.

Where it runs:

- Tool path (`send_message`, `reply_to`), after every older gate (`CheckFresh`). Hard categories send the word and hand the brain the tool result `your reply was filtered (category), it was not sent`. Soft categories (spam, invites_links, custom) first throw one nudge to rephrase, then filter. A turn that keeps tripping it stays silent after the first word.
- Backstop inside `DiscordSurface.Send` / `Say`, so everything that skips the tools (plain replies, initiative lines, DMs and posts to other channels, Roblox announcements, the dashboard Send box) is covered too. It throws `FilteredException`.
- The literal word `filtered` is exempt.

## Layers

1. Presets, deterministic and always enforced. Defaults are in `data/filter/presets.json` (embedded in the build), extra slur patterns in `data/filter/slurs.txt`.
2. Optional small AI classifier, only for lines the presets let through that have 5 or more words.

Only the listed categories filter. Flirting, swearing and dark jokes are untouched, and the older SafetyTerms gates are unchanged.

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

Toggles, the custom list, the whole-word flag, the AI switch and the model name live in the dashboard (Server tab, "Output filter") and are saved to `<data dir>/filter_settings.json`. The environment variable `FILTER_DISABLE=spam,doxxing` switches normal presets off at start; `minors_sexual` ignores it, the settings file and the dashboard.

### Adding your own

Put `<data dir>/filter_presets.json` next to the database:

```json
{"presets": [
  {"id": "homework", "label": "Homework talk", "soft": true, "patterns": ["\\bhomework\\b"], "words": ["essay due"]},
  {"id": "spam", "extra_words": ["lorem ipsum"], "extra_patterns": ["(?i)free\\s+nitro"]}
]}
```

A new id becomes a preset (on by default, toggleable in the dashboard). An existing id gets the extra patterns and words added. `patterns` are .NET regexes (case-insensitive, 150 ms match limit, bad ones are skipped), `words` match whole words. Locked presets cannot be changed. Extra slur patterns, one regex per line, go in `<data dir>/filter_slurs.txt`. Restart to reload.

## AI stage

Off unless a model name is set: `FILTER_MODEL=` in `cinder.env`, or the model box in the dashboard (the dashboard value wins). The master switch turns only this stage off; presets stay on.

- Calls Ollama on `OLLAMA_URL` with a strict JSON prompt, `{"ok":bool,"category":string}`, temperature 0, 24 tokens.
- 2.5 second hard timeout, one call at a time, cache of 500 verdicts by text hash. Timeouts and errors are never cached.
- Fails open: if the model is down, slow, answers garbage, a GPU model is loading or a game lease is active, the line goes through (presets still apply). It never calls `gpu.Ensure`.
- A block from the model is a hard category named `ai_<label>`.
- Suggested models: any 0.5B to 1.5B instruct model that is already small enough to stay resident, for example `qwen2.5:0.5b` or `qwen2.5:1.5b`. Loading a second Ollama model can push the chat model out of VRAM, so pick one that fits next to it.

### Measuring it

```
python3 tools/filter-eval/eval.py qwen2.5:1.5b
python3 tools/filter-eval/eval.py qwen2.5:1.5b --data my.jsonl
```

`tools/filter-eval/sample.jsonl` is a tiny neutral sample, one JSON object per line: `{"text": "...", "ok": true|false, "category": "none|hate|harassment|threat|self_harm|doxxing|sexual_minors|scam"}`. The script prints accuracy, recall, the false block rate and latency. The prompt in `eval.py` must match `OllamaFilterModel.Rules`.

### Fine-tuning later

Nothing is trained here. To build a custom model: collect your own labeled lines in the sample format (a few thousand, balanced, include plenty of normal banter and rude chat labeled ok, since false blocks hurt most), convert each row into a chat example with the system prompt from `Rules`, the text as the user turn and `{"ok":..,"category":..}` as the assistant turn, fine-tune a 0.5B to 1.5B instruct model with LoRA, merge, import it into Ollama, then set `FILTER_MODEL` to its name and re-run `eval.py` against a held-out file.
