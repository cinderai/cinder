# Hosted model providers

By default everything runs on Ollama, same as always. Four parts can move to a hosted API on their own:

| part | env | what it does |
|---|---|---|
| chat | `LLM_PROVIDER`, `LLM_BASE_URL`, `LLM_API_KEY`, `LLM_MODEL` | her brain: replies, tool calls, the decider, reflection, game decisions |
| vision | `VISION_PROVIDER`, `VISION_BASE_URL`, `VISION_API_KEY`, `VISION_MODEL` | looking at screens, cameras, her desktop and games |
| filter | `FILTER_PROVIDER`, `FILTER_BASE_URL`, `FILTER_API_KEY`, `FILTER_MODEL` | the AI stage of the output filter (only when `FILTER_MODEL` is set) |
| helper | `HELPER_PROVIDER`, `HELPER_BASE_URL`, `HELPER_API_KEY`, `HELPER_MODEL` | `think_deeper`, the smarter model for hard questions |

Speech to text, voice and pictures have their own settings, see [Speech to text, voice and pictures](#speech-to-text-voice-and-pictures) below.

## Providers

`*_PROVIDER` takes one of these. Named ones fill in the base URL for you.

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

`*_BASE_URL` for the chat completions kind is the part before `/chat/completions`, so it usually ends in `/v1`. For Anthropic it's the host (`/v1` on the end is fine too).

## Fallbacks

- No `LLM_PROVIDER`: chat is Ollama at `OLLAMA_URL` with `LOCAL_MODEL` (or `LLM_MODEL` if that's set).
- No `VISION_PROVIDER`: vision stays on Ollama with `VISION_MODEL`, like before. If `VISION_PROVIDER` is the same as `LLM_PROVIDER`, the base URL and key come from the `LLM_*` ones and an empty `VISION_MODEL` means "use `LLM_MODEL`". `VISION_MODEL=` (set but empty) still turns vision off.
- `FILTER_*` works the same way, the model is always `FILTER_MODEL` (or the one picked on the dashboard).
- Helper: with no `HELPER_*` set it's DeepSeek like before, and `DEEPSEEK_API_KEY`, `DEEPSEEK_BASE_URL`, `DEEPSEEK_MODEL` still work. Any `HELPER_*` value switches to the new settings; `HELPER_PROVIDER` defaults to `deepseek`, which still picks up `DEEPSEEK_API_KEY`.

She won't start if a hosted part is missing its model or key, it prints which variable to set.

## What changes when chat or vision is hosted

- **No GPU work for it.** The model isn't loaded, kept warm, unloaded or counted against her GPU budget, so the image, whisper and tts services get the whole card. The dashboard GPU tab shows the provider and model instead of Ollama's list.
- **No training.** Her LoRA training, model hygiene and the switch to a freshly trained model only work with the local model. The training tab refuses to start and says why, and so does `cinder train run`.
- **Her persona is tuned for the local model.** A hosted model reads the same persona and rules, but it wasn't trained on her chats, so she'll sound more generic, may refuse things the local model does, and can ignore some of the short-message habits. Expect to tweak `persona.md`.
- **Tool calling quality varies a lot.** Big hosted models usually call tools better than an 8B local one. Small or cheap ones sometimes answer in plain text instead, which still works (it gets posted as a reply), but things like reactions get lost. Models without tool support fail with a 400.
- **Cost.** Every message in the channel she looks at goes out with the full persona, recent chat and every tool schema, roughly 5 to 10 thousand tokens per reply round, plus the decider asking "should she answer" for a lot of messages. A busy server adds up fast. Watch your provider's usage page the first days.
- **Latency.** Usually a second or two per round, a tool-heavy reply can take a few rounds. `LLM_TIMEOUT` (default 90 s) covers the whole reply.
- **Privacy.** Chats, screen frames and camera frames leave your machine and go to the provider.
- **Rate limits.** 429 and 5xx answers are retried up to three times, waiting for `Retry-After` when the provider sends it. If it asks for a longer wait than the time left, the reply fails instead.
- `LLM_MAX_TOKENS` (default 1024) is the reply cap for Anthropic, which needs one. The others only get a cap where Cinder already sets one.
- **Thinking models.** Some small jobs ask for a handful of tokens (the decider wants 4). Hosted models get at least `LLM_MIN_TOKENS` (default 512) so a model that thinks first still gets to the answer, and if a reply comes back empty because it hit the cap, it's asked once more with four times the room. Thinking still costs tokens and time on every decider call, so a model without thinking (or with it turned off on the provider's side) is cheaper and quicker for chat.

## Keys

API keys from these settings never show up in logs, the dashboard or error messages: the exact key and anything shaped like one (`sk-...`, `AIza...`) is replaced with `[hidden]`. They're also added to the list her shell and desktop scrub from output.

## How the translation works

Inside Cinder every message is Ollama shaped: `role`, `content`, `images` (base64) and `tool_calls` with `function.name` and `function.arguments`. The hosted clients turn that into each wire format and back:

- **Tool calls.** The provider's call id is kept on the call, and tool results (which only carry the tool name) are matched back to the calls in order. A text-only tool call (the fallback for models that type the call out) has no id, so it's sent as plain text, never as a fake id.
- **Arguments.** Chat completions sends arguments as a JSON string, Cinder parses it. Broken JSON reaches the tool as text, so the tool's normal "bad arguments" answer goes back to the model.
- **Anthropic.** System messages at the start go in `system`, later ones become user notes. Tool results go first in the next user turn, failed ones (`error: ...`) get `is_error`, turns of the same role are merged, and the conversation always starts with a user turn.
- **Images.** `image_url` data URLs for chat completions, base64 `image` blocks for Anthropic. The type (jpeg, png, gif, webp) is read from the bytes.
- **Thinking.** `<think>` blocks, `reasoning_content` and Anthropic thinking blocks are dropped, she never says them out loud and they're never sent back.
- **No streaming.** Cinder asks for whole replies, same as with Ollama.

## Speech to text, voice and pictures

By default Cinder sends voice audio, speech and picture prompts to her own services from `cinder-ui/services` (`WHISPER_URL`, `TTS_URL`, `IMAGE_URL`). Each of the three can be moved to a hosted API on its own. Leave `*_PROVIDER` empty (or set it to `local`) and nothing changes.

| part | env | providers |
|---|---|---|
| speech to text | `WHISPER_PROVIDER`, `WHISPER_BASE_URL`, `WHISPER_API_KEY`, `WHISPER_MODEL` | `openai`, `groq`, `together`, `custom` |
| her voice | `TTS_PROVIDER`, `TTS_BASE_URL`, `TTS_API_KEY`, `TTS_MODEL`, `TTS_VOICE` | `openai`, `groq`, `together`, `custom`, `elevenlabs` |
| pictures | `IMAGE_PROVIDER`, `IMAGE_BASE_URL`, `IMAGE_API_KEY`, `IMAGE_MODEL` | `openai`, `together`, `custom` |

`*_BASE_URL` is only needed for `custom` or to go through a proxy. `custom` means any server that speaks the OpenAI routes (LocalAI, Speaches, Kokoro-FastAPI, vLLM and so on); its key may be empty. Every other provider needs its key, and without one the call fails before anything is sent.

### Speech to text

`POST {base}/audio/transcriptions`, multipart: `file` (16 kHz mono wav), `model`, `language`, `prompt`, `temperature=0`, `response_format`.

| provider | base url | default model | notes |
|---|---|---|---|
| openai | `https://api.openai.com/v1` | `gpt-4o-mini-transcribe` | `whisper-1` also works and gives segments |
| groq | `https://api.groq.com/openai/v1` | `whisper-large-v3-turbo` | segments |
| together | `https://api.together.xyz/v1` | `openai/whisper-large-v3` | segments |
| custom | required | required | |

- `WHISPER_LANGUAGE` (default `en`) and `WHISPER_HOTWORDS` (default `Cinder`, sent as the prompt) are the same knobs the local server uses.
- Models with `whisper` in the name ask for `verbose_json`. Segments the local server would drop (no-speech chance above 0.6 with average log-prob below -0.7) are dropped the same way. `gpt-4o-*-transcribe` has no segments, so that filter is skipped for it.
- The local server's ghost list (`thank you`, `thanks for watching`, a lone `cinder`, `hotwords cinder` and the rest) is applied to every reply, so the API echoing her name on silence doesn't wake her.
- Clips shorter than a wav header are refused (400), and an empty wav comes back as "" without a request.
- Lost: the local voice-activity filter and its second pass. Word timestamps aren't used anywhere, so nothing else changes.
- Set `WHISPER_MODEL` only to the API's model name. The local `whisper_server.py` reads the same variable from `cinder.env`, so don't run the local whisper service with a hosted model name in there.

### Her voice

| provider | route | default model | default voice | audio asked for |
|---|---|---|---|---|
| openai | `POST {base}/audio/speech` | `gpt-4o-mini-tts` | `nova` | `pcm` (24 kHz) |
| groq, together, custom | `POST {base}/audio/speech` | required | required | `wav` |
| elevenlabs | `POST {base}/text-to-speech/{voice}?output_format=pcm_24000`, header `xi-api-key` | `eleven_flash_v2_5` | required (voice id) | raw pcm |

- The text gets the local server's cleaning: links become "a link", markdown marks and emoji go, and it's cut to 600 characters. `[laugh]`, `[giggle]`, `[sigh]`, `[gasp]`, `[hmm]` and `[aww]` turn into the same sound words (`hahaha`, `hehe`, `haah` ...) so the API doesn't read the brackets out.
- Her voice chain still runs, on the bot's machine through `ffmpeg`: `highpass`, `rubberband` pitch and tempo (`TTS_PITCH` 1.1, `TTS_TEMPO` 1.04, with the same small random wobble per line), `treble`, then the compressor and loudness pass. The result is 48 kHz mono 16-bit wav, the same format the local service returns, so playback and the avatar's mouth movement work unchanged. Dashboard voice tuning (pitch, speed) also still works.
- If `ffmpeg` has no `rubberband`, it falls back to `asetrate`/`atempo` (pitch also moves formants, so she sounds a bit more chipmunk). If `ffmpeg` fails completely, the API audio is played as it came and the log says so once. `TTS_CHAIN=0` turns the chain off.
- Dashboard "length" tuning is sent as the API `speed` (1/length). `TTS_SPEED` sets it otherwise (default 1, not sent). ElevenLabs only takes 0.7 to 1.2.
- `TTS_INSTRUCTIONS` is passed to OpenAI's `gpt-4o-mini-tts` (for example "playful, a little sleepy").
- Lost: the Piper voice itself, so she sounds like the API voice run through her chain. Sound tags lose their own pitch lift and stretch, and a sound is no longer a separate clip with a pause.
- `TTS_VOICE` is also read by the local `tts_server.py` (as a Piper voice). A Piper-style name (`en_GB-...`) is ignored for hosted voices and `nova` is used for OpenAI.

### Pictures

| provider | body | default model |
|---|---|---|
| openai | `{model, prompt, n: 1, size}` plus `response_format: b64_json` for `dall-e-*`, `quality` if `IMAGE_QUALITY` is set | `gpt-image-1` |
| together | `{model, prompt, n: 1, width, height, response_format: b64_json, output_format: png, negative_prompt}`, `steps` if `IMAGE_STEPS` is set | `black-forest-labs/FLUX.1-schnell` |
| custom | same as openai | required |

- Size: her usual 832x1216 becomes `1024x1536` on gpt-image (`1024x1792` on dall-e-3, `1024x1024` on dall-e-2). `IMAGE_SIZE` forces one. Together gets the local server's size rules (512 to 1536 a side, at most 1024x1216 pixels, multiples of 16).
- Replies with `b64_json` or an `https` `url` both work. The url is downloaded without the API key, capped at 25 MB.
- Self-portraits put her look in front of the prompt, as the local server does (`LOOK_FILE`, else `look.txt` in `CINDER_ROOT`, else the built-in look).
- Safety: before any prompt leaves the machine, the bot runs the local server's `blocked()` check (sexual words, and loli/shota always), her `Spicy` words, the full minor check (ages, school words, teen, kid and the rest, with leetspeak and spaced letters folded) and the real-person check (celebrity, streamer and politician words and names, Discord mentions). It checks both the prompt and the prompt with her look added. A hit is refused with the same `400 refused` the local server gives, and only the reason is logged, not the prompt. The camera words in the real-person list (`photo`, `realistic`, `irl` ...) are allowed, because "a photo of a sunset" is fine. The other tier (`nsfw`) is refused like it is locally.
- Cost: on top of her normal picture gaps, `IMAGE_MAX_PER_HOUR` (default 20, 0 turns hosted pictures off) caps hosted pictures per hour. Each picture counts once even when it fails, but one picture can be up to 2 requests (a retry on 429/5xx), and her picture tool tries a failed picture once more.
- Lost: reference pictures (IP-Adapter) and her look LoRA. Her selfies follow the look text only and will drift. Progress messages ("step 12 of 28") don't show, and the negative prompt only goes to Together. Image edits aren't used.

### Every hosted part

- Keys are sent only as `Authorization: Bearer` (or `xi-api-key` for ElevenLabs). They are added to the log redactor and her shell and desktop secret lists. They are also cut out of any error text, along with anything that looks like `sk-...` or `Bearer ...`, before it's logged or shown.
- 429 and 5xx are retried with backoff (`Retry-After` is honoured, capped at 20 s): 3 tries for speech and voice (`API_RETRIES`), 2 for pictures. Bad requests and timeouts aren't retried. Timeouts: `WHISPER_TIMEOUT` 30 s, `TTS_TIMEOUT` 45 s, `IMAGE_TIMEOUT` 180 s.
- Hosted parts skip the GPU handling: the GPU manager doesn't load or unload them or count their memory, the warm keeper doesn't pin or load them, and they work while training holds the GPU. The dashboard GPU tab lists them under `manager.remote`. Their health dot is green while a key is set and the last call wasn't rejected for auth. No request is made just to check health.
- Voice audio, transcripts, spoken replies and picture prompts leave the machine and go to the provider.
