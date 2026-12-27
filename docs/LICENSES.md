# Licenses of other things

The code in all four repos is GPL-3.0. This page is about everything else: the art, the models and the programs the installer downloads.

I'm not a lawyer and this isn't legal advice. I looked the licenses up on 2026-12-27, read the linked page yourself before you do something serious with a model.

## Her art

Her avatar, outfits, scenes and the Activity pictures in `cinder-ui` are AI-generated. I made them with [Animagine XL 4.0](https://huggingface.co/cagliostrolab/animagine-xl-4.0) and my own LoRA for her look, then cut and touched them up with the scripts in `avatar_tools`, `scene_assets` and `activity_assets`. They're covered by the repo license (GPL-3.0) unless a file says otherwise. The LoRA and the Animagine weights aren't in the repos.

## Models

No model weights are in the repos. The installer or Ollama downloads them, and each one keeps its own license.

These are the defaults. "GPU" is an NVIDIA card, "CPU" is a machine without one. AMD and Intel cards get something from the same list that fits.

| part | default on | model | license |
|---|---|---|---|
| chat | GPU | [huihui_ai/qwen3-abliterated:8b](https://ollama.com/huihui_ai/qwen3-abliterated) | Apache-2.0 |
| chat | CPU | [qwen3:4b](https://ollama.com/library/qwen3), or qwen3:1.7b with little RAM | Apache-2.0 |
| vision | GPU | [qwen2.5vl:3b](https://ollama.com/library/qwen2.5vl) | unclear, see below |
| vision | CPU | [moondream](https://huggingface.co/vikhyatk/moondream2) | Apache-2.0 |
| speech to text | GPU / CPU | Whisper [small](https://huggingface.co/Systran/faster-whisper-small) / [base](https://huggingface.co/Systran/faster-whisper-base) | MIT |
| voice | both | Piper [en_GB-jenny_dioco-medium](https://huggingface.co/rhasspy/piper-voices/tree/main/en/en_GB/jenny_dioco/medium) | free to use, also commercially, but you have to credit the voice, see below |
| pictures | GPU | [Animagine XL 4.0](https://huggingface.co/cagliostrolab/animagine-xl-4.0) | CreativeML Open RAIL++-M, it has a list of things you can't use it for |
| pictures | CPU | [SD Turbo](https://huggingface.co/stabilityai/sd-turbo) ([GGUF copy](https://huggingface.co/gpustack/stable-diffusion-v2-1-turbo-GGUF)) | [Stability AI Community License](https://huggingface.co/stabilityai/sd-turbo/blob/main/LICENSE.md), read it before commercial use. The GGUF page doesn't name a license itself |

**Qwen2.5-VL 3B.** Its makers put the 3B size under the [Qwen Research License](https://huggingface.co/Qwen/Qwen2.5-VL-3B-Instruct/blob/main/LICENSE), which is for non-commercial use only. Ollama ships the same model with the Apache-2.0 text. I'd go with the strict one. The 7B is Apache-2.0 on both, so pick `qwen2.5vl:7b` if that matters to you.

**Her voice is "Jenny (Dioco)".** The [dataset](https://github.com/dioco-group/jenny-tts-dataset) asks that software using the voice names it, so if you show her to other people, keep that credit somewhere.

The other choices in the installer:

| part | model | license |
|---|---|---|
| chat | [qwen3](https://huggingface.co/Qwen/Qwen3-8B) 8B and 14B | Apache-2.0 |
| vision | [qwen2.5vl:7b](https://huggingface.co/Qwen/Qwen2.5-VL-7B-Instruct) | Apache-2.0 |
| speech to text | Whisper tiny, medium, [distil-large-v3](https://huggingface.co/Systran/faster-distil-whisper-large-v3), [large-v3](https://huggingface.co/Systran/faster-whisper-large-v3) | MIT |
| voice | [Alba](https://huggingface.co/rhasspy/piper-voices/blob/main/en/en_GB/alba/medium/MODEL_CARD) | CC BY 4.0 for the recordings |
| voice | [Amy](https://huggingface.co/rhasspy/piper-voices/blob/main/en/en_US/amy/medium/MODEL_CARD) | check upstream, the model card only points at [mimic3-voices](https://github.com/MycroftAI/mimic3-voices) |
| voice | [HFC female](https://huggingface.co/rhasspy/piper-voices/blob/main/en/en_US/hfc_female/medium/MODEL_CARD) | CC BY-NC-SA 4.0 for the recordings, so not for commercial use |
| voice | [Lessac](https://huggingface.co/rhasspy/piper-voices/blob/main/en/en_US/lessac/medium/MODEL_CARD) | the recordings are under a [research license](https://www.cstr.ed.ac.uk/projects/blizzard/2013/lessac_blizzard2013/license.html) |
| pictures | [Stable Diffusion XL base 1.0](https://huggingface.co/stabilityai/stable-diffusion-xl-base-1.0) | CreativeML Open RAIL++-M |
| pictures | [SDXL Turbo](https://huggingface.co/stabilityai/sdxl-turbo) ([GGUF copy](https://huggingface.co/gpustack/stable-diffusion-xl-1.0-turbo-GGUF)) | Stability AI non-commercial community license |
| pictures | [Stable Diffusion 1.5](https://huggingface.co/second-state/stable-diffusion-v1-5-GGUF) | CreativeML Open RAIL-M |
| reference pictures | [IP-Adapter](https://huggingface.co/h94/IP-Adapter) | Apache-2.0 |

The [piper-voices](https://huggingface.co/rhasspy/piper-voices) collection says MIT as a whole. What's in the tables is what each voice's own model card says about the recordings behind it.

Models you add yourself aren't in here, look at their page.

## Programs

The installer gets these from their own projects. None of them are in the repos.

| program | license |
|---|---|
| [Ollama](https://github.com/ollama/ollama) | MIT |
| [libdave](https://github.com/discord/libdave) | MIT |
| [faster-whisper](https://github.com/SYSTRAN/faster-whisper) | MIT |
| [whisper.cpp](https://github.com/ggml-org/whisper.cpp) | MIT |
| [stable-diffusion.cpp](https://github.com/leejet/stable-diffusion.cpp) | MIT |
| [Piper](https://github.com/OHF-Voice/piper1-gpl) | GPL-3.0 |
| [Caddy](https://github.com/caddyserver/caddy) | Apache-2.0 |
| [oauth2-proxy](https://github.com/oauth2-proxy/oauth2-proxy) | MIT |
| [cloudflared](https://github.com/cloudflare/cloudflared) | Apache-2.0 |

Hosted providers have their own terms.

## Code from other people

Each repo with somebody else's code in it lists that in its own `THIRD-PARTY-NOTICES.md`: [cinder](../THIRD-PARTY-NOTICES.md), [cinder-ui](https://github.com/cinderai/cinder-ui/blob/main/THIRD-PARTY-NOTICES.md) and [cinder-installer](https://github.com/cinderai/cinder-installer/blob/main/THIRD-PARTY-NOTICES.md). cinder-browser has none.
