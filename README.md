<div align="center">

# Now

**Local real-time speech & text translation — with natural neural voice.**

*Windows + Android*

[![CI/CD Pipeline](https://github.com/everything-ok/now/actions/workflows/dotnet-build.yml/badge.svg)](https://github.com/everything-ok/now/actions/workflows/dotnet-build.yml)
[![Latest Release](https://img.shields.io/github/v/release/everything-ok/now)](https://github.com/everything-ok/now/releases/latest)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20%7C%20Android-blue)
![License](https://img.shields.io/badge/license-Apache--2.0-green)

[English](README.md) | [中文](README.zh-CN.md)

</div>

---

## What is Now

**Now** turns speech and copied text into instant translations, shown as a
floating caption card on your desktop and read out loud with a natural
neural voice. The speech recognition runs **fully offline** on your machine
(sherpa-onnx), the default translation engine and the neural TTS are free —
no key, no account, no Copilot+ PC required.

> Based on the open-source [LiveCaptions-Translator](https://github.com/SakiRinn/LiveCaptions-Translator)
> (Apache-2.0). Now replaces the Live Captions dependency with a local
> streaming recognizer and adds its own floating-ball UI.

## Highlights

| | |
|---|---|
| 🎙 **Real-time speech translation** | Microphone or system audio (meetings, videos, games) — recognized locally with a streaming bilingual (zh/en) model, translated while you speak |
| 📋 **Copy = translate** | Copy any text (Ctrl+C) and the translation appears instantly; the code filter skips code lines, hard-wrapped PDF text is re-joined |
| 🔊 **Natural neural voice** | Translations are read out loud with Microsoft Edge neural voices — native **US / UK English accents**, Chinese voices, adjustable rate; falls back to the offline Windows engine without network |
| ⚪ **Floating ball** | One-click pause/resume, drag anywhere, click the caption card to pin it, auto display duration by text length |
| 🖥 **Resident-friendly** | System tray with quick menu, global hotkeys (pause / speech toggle / selection translate), auto start with Windows |
| 🔌 **Local HTTP API** | `127.0.0.1:60830` — `/translate`, `/live`, `/state`, token protected; integrate with anything |
| 📱 **Android app** | Same idea on your phone: local streaming ASR, floating captions, copy-to-translate |

## Translation engines

Free without any key: **Google / Google2** (public endpoints), self-hosted
**Ollama / LMStudio / MTranServer / LibreTranslate**. Bring your own key:
**OpenAI-compatible, OpenRouter, DeepL, Youdao, Baidu**.

## Quick start (Windows)

1. Download **`Now-win-x64-withruntime.zip`** from
   [Releases](https://github.com/everything-ok/now/releases/latest)
   (fully self-contained; the plain `Now-win-x64.exe` needs the .NET 8
   Desktop Runtime).
2. Run `Now.exe`. The speech model (~200 MB) downloads on first launch —
   after that everything is offline.
3. That's it. Speak, or copy some text. The floating ball shows
   "识别中" (recognizing) while listening.

Global hotkeys: <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>P</kbd> pause/resume ·
<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>S</kbd> toggle speech ·
<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>D</kbd> translate selection.

Detailed usage (Chinese): [`now/NOW-使用说明.md`](now/NOW-使用说明.md).

## Build

```bash
# Windows (WPF, .NET 8)
dotnet publish now/LiveCaptionsTranslator.csproj -c Release -r win-x64 --self-contained true

# Tests
dotnet test tests/LiveCaptionsTranslator.Tests/LiveCaptionsTranslator.Tests.csproj

# Android (Kotlin, Gradle)
cd android && ./gradlew assembleDebug
```

Pushing a `v*` tag triggers CI, which builds x64/arm64 (with and without
runtime) and publishes them to a GitHub Release automatically.

## License

Apache-2.0. See [`now/LICENSE`](now/LICENSE).
