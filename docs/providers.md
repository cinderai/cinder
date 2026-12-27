# Hosted model providers

By default everything runs on Ollama. You can move any of these four parts to a hosted API, each one by itself:

| part | env | what it does |
|---|---|---|
| chat | `LLM_PROVIDER`, `LLM_BASE_URL`, `LLM_API_KEY`, `LLM_MODEL` | her brain: replies, tool calls, the decider, reflection, game decisions |
| vision | `VISION_PROVIDER`, `VISION_BASE_URL`, `VISION_API_KEY`, `VISION_MODEL` | looking at screens, cameras, her desktop and games |
| filter | `FILTER_PROVIDER`, `FILTER_BASE_URL`, `FILTER_API_KEY`, `FILTER_MODEL` | the AI stage of the output filter (only when `FILTER_MODEL` is set) |
| helper | `HELPER_PROVIDER`, `HELPER_BASE_URL`, `HELPER_API_KEY`, `HELPER_MODEL` | `think_deeper`, the smarter model for hard questions |

Speech to text, voice and pictures are set up separately, see [Speech to text, voice and pictures](#speech-to-text-voice-and-pictures) below.

## Providers

`*_PROVIDER` takes one of these. The named ones fill in the base URL for you.

| provider | wire | default base URL | key | chat | vision | tools | notes |
|---|---|---|---|---|---|---|---|
| `ollama` (default) | Ollama `/api/chat` | `OLLAMA_URL` | none | yes | yes | yes | unchanged, GPU juggling and training work as before |
| `openai` | chat completions | `https://api.openai.com/v1` | needed | yes | yes | yes | reasoning models get `max_completion_tokens` and no temperature on their own |
| `deepseek` | chat completions | `https://api.deepseek.com` | needed | yes | no | yes | `deepseek-reasoner` thinking is dropped before she talks |
| `openrouter` | chat completions | `https://openrouter.ai/api/v1` | needed | yes | depends on model | depends on model | pick a model that lists tool support |
| `groq` | chat completions | `https://api.groq.com/openai/v1` | needed | yes | vision models only | yes | very fast, tight rate limits on free keys |
| `together` | chat completions | `https://api.together.xyz/v1` | needed | yes | vision models only | most models | |
| `mistral` | chat completions | `https://api.mistral.ai/v1` | needed | yes | pixtral models | yes | |
| `gemini` | chat completions (Google's OpenAI endpoint) | `https://generativelanguage.googleapis.com/v1beta/openai` | needed | yes | yes | yes | |
| `anthropic` | Messages API `/v1/messages` | `https://api.anthropic.com` | needed | yes | yes | yes | temperature is capped at 1 |
| `custom` (or `openai-compatible`) | chat completions | set `*_BASE_URL` | optional | yes | if the server does | if the server does | LM Studio, vLLM, llama.cpp server, LiteLLM and so on |

For the chat completions ones, `*_BASE_URL` is the part before `/chat/completions`, so it usually ends in `/v1`. For Anthropic it's just the host (`/v1` on the end is fine too).

## Fallbacks

- No `LLM_PROVIDER`: chat is Ollama at `OLLAMA_URL` with `LOCAL_MODEL` (or `LLM_MODEL` if that's set).
- No `VISION_PROVIDER`: vision stays on Ollama with `VISION_MODEL`. If `VISION_PROVIDER` is the same as `LLM_PROVIDER`, the base URL and key come from the `LLM_*` ones, and an empty `VISION_MODEL` means "use `LLM_MODEL`". `VISION_MODEL=` (set but empty) still turns vision off.
- `FILTER_*` works the same way, except the model is always `FILTER_MODEL` (or whatever you picked on the dashboard).
- Helper: with no `HELPER_*` set it's DeepSeek, and `DEEPSEEK_API_KEY`, `DEEPSEEK_BASE_URL`, `DEEPSEEK_MODEL` still work. Setting any `HELPER_*` value switches to the new settings. `HELPER_PROVIDER` defaults to `deepseek`, which still picks up `DEEPSEEK_API_KEY`.

If a hosted part is missing its model or key she won't start, and she prints which variable to set.

## What changes when chat or vision is hosted

When a model is hosted she does no GPU work for it. It isn't loaded, kept warm, unloaded or counted against her GPU budget, so the image, whisper and tts services get the whole card. The dashboard GPU tab shows the provider and model where Ollama's list would be.

Training only works with the local model. That covers her LoRA training, model hygiene and switching to a freshly trained model. The training tab won't start and says why, and `cinder train run` does the same.

Her persona is tuned for the local model. A hosted one reads the same persona and rules but never trained on her chats, so she'll sound more generic, might refuse stuff the local model does, and can ignore some of the short-message habits. Expect to tweak `persona.md`.

Some other things to know:

- Tool calling quality varies a lot. Big hosted models usually call tools better than an 8B local one. Small or cheap ones sometimes just answer in plain text, which still works (it gets posted as a reply), but things like reactions get lost. Models without tool support fail with a 400.
- It costs money. Every message she looks at in the channel goes out with the full persona, recent chat and every tool schema, roughly 5 to 10 thousand tokens per reply round, and on top of that the decider asks "should she answer" for a lot of messages. A busy server adds up fast, so watch your provider's usage page the first few days.
- Latency is usually a second or two per round, and a tool-heavy reply can take a few rounds. `LLM_TIMEOUT` (default 90 s) covers the whole reply.
- Chats, screen frames and camera frames leave your machine and go to the provider.
- 429 and 5xx answers get retried up to three times, waiting for `Retry-After` if the provider sends it. If it asks for longer than the time left, the reply just fails.
- `LLM_MAX_TOKENS` (default 1024) is the reply cap for Anthropic, which needs one. The others only get a cap where Cinder already sets one.
- Thinking models: some small jobs only ask for a handful of tokens (the decider wants 4). Hosted models get at least `LLM_MIN_TOKENS` (default 512) so one that thinks first still reaches the answer. If a reply comes back empty because it hit the cap, she asks once more with four times the room. Thinking still costs tokens and time on every decider call, so for chat a model without it (or with it turned off on the provider's side) is cheaper and quicker.

## Keys

API keys from these settings never show up in logs, the dashboard or error messages. The exact key, and anything shaped like one (`sk-...`, `AIza...`), gets replaced with `[hidden]`. They also go on the list her shell and desktop scrub from output.

## How the translation works

Inside Cinder every message is Ollama shaped: `role`, `content`, `images` (base64) and `tool_calls` with `function.name` and `function.arguments`. The hosted clients convert that to each wire format and back.

The provider's call id is kept on each tool call, and tool results (which only carry the tool name) get matched back to the calls in order. A text-only tool call (the fallback for models that type the call out) has no id, so it goes as plain text and never gets a fake one. Chat completions sends arguments as a JSON string which Cinder parses. If the JSON is broken the tool gets it as text, so the model gets the tool's normal "bad arguments" answer back.

For Anthropic, system messages at the start go in `system` and later ones become user notes. Tool results go first in the next user turn, failed ones (`error: ...`) get `is_error`, turns with the same role are merged, and the conversation always starts with a user turn.

Images are `image_url` data URLs for chat completions and base64 `image` blocks for Anthropic, with the type (jpeg, png, gif, webp) read from the bytes. `<think>` blocks, `reasoning_content` and Anthropic thinking blocks are dropped, so she never says them out loud and they're never sent back. There's no streaming, Cinder asks for whole replies (Ollama too).

## Speech to text, voice and pictures

By default voice audio, speech and picture prompts go to her own services from `cinder-ui/services` (`WHISPER_URL`, `TTS_URL`, `IMAGE_URL`). You can move each of the three to a hosted API by itself. Leave `*_PROVIDER` empty (or set it to `local`) and nothing changes.

| part | env | providers |
|---|---|---|
| speech to text | `WHISPER_PROVIDER`, `WHISPER_BASE_URL`, `WHISPER_API_KEY`, `WHISPER_MODEL` | `openai`, `groq`, `together`, `custom` |
| her voice | `TTS_PROVIDER`, `TTS_BASE_URL`, `TTS_API_KEY`, `TTS_MODEL`, `TTS_VOICE` | `openai`, `groq`, `together`, `custom`, `elevenlabs` |
| pictures | `IMAGE_PROVIDER`, `IMAGE_BASE_URL`, `IMAGE_API_KEY`, `IMAGE_MODEL` | `openai`, `together`, `custom` |

You only need `*_BASE_URL` for `custom` or to go through a proxy. `custom` is any server that speaks the OpenAI routes (LocalAI, Speaches, Kokoro-FastAPI, vLLM and so on) and its key can be empty. Every other provider needs its key, and without it the call fails before anything is sent.

### Speech to text

`POST {base}/audio/transcriptions`, multipart: `file` (16 kHz mono wav), `model`, `language`, `prompt`, `temperature=0`, `response_format`.

| provider | base url | default model | notes |
|---|---|---|---|
| openai | `https://api.openai.com/v1` | `gpt-4o-mini-transcribe` | `whisper-1` also works and gives segments |
| groq | `https://api.groq.com/openai/v1` | `whisper-large-v3-turbo` | segments |
| together | `https://api.together.xyz/v1` | `openai/whisper-large-v3` | segments |
| custom | required | required | |

- `WHISPER_LANGUAGE` (default `en`) and `WHISPER_HOTWORDS` (default `Cinder`, sent as the prompt) are the same knobs the local server has.
- Models with `whisper` in the name ask for `verbose_json`, and segments the local server would drop (no-speech chance above 0.6 with average log-prob below -0.7) get dropped the same way. `gpt-4o-*-transcribe` has no segments so that filter is skipped.
- The local server's ghost list (`thank you`, `thanks for watching`, a lone `cinder`, `hotwords cinder` and the rest) runs on every reply, so the API echoing her name on silence doesn't wake her.
- Clips shorter than a wav header are refused (400). An empty wav comes back as "" without a request.
- You lose the local voice-activity filter and its second pass. Word timestamps aren't used anywhere so nothing else changes.
- Only set `WHISPER_MODEL` to the API's model name. The local `whisper_server.py` reads the same variable from `cinder.env`, so don't run the local whisper service with a hosted model name in there.

### Her voice

| provider | route | default model | default voice | audio asked for |
|---|---|---|---|---|
| openai | `POST {base}/audio/speech` | `gpt-4o-mini-tts` | `nova` | `pcm` (24 kHz) |
| groq, together, custom | `POST {base}/audio/speech` | required | required | `wav` |
| elevenlabs | `POST {base}/text-to-speech/{voice}?output_format=pcm_24000`, header `xi-api-key` | `eleven_flash_v2_5` | required (voice id) | raw pcm |

- The text gets the same cleaning as on the local server: links become "a link", markdown marks and emoji are removed, and it's cut to 600 characters. `[laugh]`, `[giggle]`, `[sigh]`, `[gasp]`, `[hmm]` and `[aww]` turn into sound words (`hahaha`, `hehe`, `haah` ...) so the API doesn't read the brackets out.
- Her voice chain still runs on the bot's machine through `ffmpeg`: `highpass`, `rubberband` pitch and tempo (`TTS_PITCH` 1.1, `TTS_TEMPO` 1.04, with the same small random wobble per line), `treble`, then the compressor and loudness pass. Out comes 48 kHz mono 16-bit wav, same as the local service, so playback and the avatar's mouth movement work as before. Dashboard voice tuning (pitch, speed) works too.
- If `ffmpeg` has no `rubberband` it falls back to `asetrate`/`atempo` (pitch also moves formants, so she sounds a bit more chipmunk). If `ffmpeg` fails completely the API audio is played as it came and the log says so once. `TTS_CHAIN=0` turns the chain off.
- Dashboard "length" tuning is sent as the API `speed` (1/length), otherwise `TTS_SPEED` sets it (default 1, not sent). ElevenLabs only takes 0.7 to 1.2.
- `TTS_INSTRUCTIONS` is passed to OpenAI's `gpt-4o-mini-tts` (for example "playful, a little sleepy").
- You lose the Piper voice itself, so she sounds like the API voice run through her chain. Sound tags lose their own pitch lift and stretch, and a sound isn't a separate clip with a pause anymore.
- The local `tts_server.py` reads `TTS_VOICE` too (as a Piper voice). Hosted voices ignore a Piper-style name (`en_GB-...`), and OpenAI uses `nova` instead.

### Pictures

| provider | body | default model |
|---|---|---|
| openai | `{model, prompt, n: 1, size}` plus `response_format: b64_json` for `dall-e-*`, `quality` if `IMAGE_QUALITY` is set | `gpt-image-1` |
| together | `{model, prompt, n: 1, width, height, response_format: b64_json, output_format: png, negative_prompt}`, `steps` if `IMAGE_STEPS` is set | `black-forest-labs/FLUX.1-schnell` |
| custom | same as openai | required |

- Size: her usual 832x1216 becomes `1024x1536` on gpt-image (`1024x1792` on dall-e-3, `1024x1024` on dall-e-2), and `IMAGE_SIZE` forces one. Together gets the local server's size rules (512 to 1536 a side, at most 1024x1216 pixels, multiples of 16).
- Replies with `b64_json` or an `https` `url` both work. The url is downloaded without the API key and capped at 25 MB.
- Self-portraits put her look in front of the prompt like the local server does (`LOOK_FILE`, else `look.txt` in `CINDER_ROOT`, else the built-in look).
- Safety: before any prompt leaves the machine the bot runs the local server's `blocked()` check (sexual words, and loli/shota always), her `Spicy` words, the full minor check (ages, school words, teen, kid and the rest, with leetspeak and spaced letters folded) and the real-person check (celebrity, streamer and politician words and names, Discord mentions). Both the bare prompt and the prompt with her look added are checked. A hit gets the same `400 refused` the local server gives, and only the reason is logged, never the prompt. The camera words in the real-person list (`photo`, `realistic`, `irl` ...) are allowed because "a photo of a sunset" is fine. The other tier (`nsfw`) is refused, same as locally.
- Cost: on top of her normal picture gaps, `IMAGE_MAX_PER_HOUR` (default 20, 0 turns hosted pictures off) caps hosted pictures per hour. A picture counts once even when it fails, but one can be up to 2 requests (a retry on 429/5xx), and her picture tool tries a failed picture once more.
- You lose reference pictures (IP-Adapter) and her look LoRA, so her selfies only follow the look text and will drift. Progress messages ("step 12 of 28") don't show, the negative prompt only goes to Together, and image edits aren't used.

### Every hosted part

- Keys are only sent as `Authorization: Bearer` (or `xi-api-key` for ElevenLabs). They're added to the log redactor and her shell and desktop secret lists, and cut out of any error text (along with anything that looks like `sk-...` or `Bearer ...`) before it's logged or shown.
- 429 and 5xx are retried with backoff (`Retry-After` is honoured, capped at 20 s): 3 tries for speech and voice (`API_RETRIES`), 2 for pictures. Bad requests and timeouts aren't retried. Timeouts are `WHISPER_TIMEOUT` 30 s, `TTS_TIMEOUT` 45 s and `IMAGE_TIMEOUT` 180 s.
- Hosted parts skip the GPU handling. The GPU manager doesn't load, unload or count them, the warm keeper doesn't pin or load them, and they keep working while training holds the GPU. The dashboard GPU tab lists them under `manager.remote`. Their health dot is green while a key is set and the last call wasn't rejected for auth, and no request is made just to check health.
- Voice audio, transcripts, spoken replies and picture prompts leave the machine and go to the provider.
