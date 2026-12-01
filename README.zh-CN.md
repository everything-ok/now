<div align="center">

# Now

**本地离线语音识别 + 神经语音朗读的实时翻译工具**——说话即译、复制即译、译文自然朗读。

*Windows + Android*

[![CI/CD Pipeline](https://github.com/everything-ok/now/actions/workflows/dotnet-build.yml/badge.svg)](https://github.com/everything-ok/now/actions/workflows/dotnet-build.yml)
[![Latest Release](https://img.shields.io/github/v/release/everything-ok/now)](https://github.com/everything-ok/now/releases/latest)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20%7C%20Android-blue)
![License](https://img.shields.io/badge/license-Apache--2.0-green)

[English](README.md) | [中文](README.zh-CN.md)

</div>

---

## 简介

**Now** 把语音和复制的文字即时翻译成目标语言，以悬浮字幕卡片显示在桌面上，并用
自然的神经网络语音朗读出来。语音识别在本地**完全离线**运行（sherpa-onnx 流式
中英双语模型），默认翻译引擎与神经朗读均**免费**——无需 key、无需注册、无需
Copilot+ PC。

> 原名 LiveCaptions Translator，基于开源项目
> [SakiRinn/LiveCaptions-Translator](https://github.com/SakiRinn/LiveCaptions-Translator)
> （Apache-2.0）修改。Now 用本地流式识别替代了对 Windows 实时字幕的依赖，
> 并重构了自己的悬浮球界面。

## 功能亮点

| | |
|---|---|
| 🎙 **实时语音翻译** | 麦克风或系统声音（会议/视频/游戏）→ 本地流式识别（中英双语、离线）→ 边说边出译文 |
| 📋 **复制即翻** | 复制任意文字（Ctrl+C）自动翻译；代码行自动过滤，PDF 硬换行自动合并 |
| 🔊 **神经语音朗读** | 译文用 Edge 神经语音朗读——**美音/英音**母语发音、中文声库，语速可调；断网自动回退离线引擎 |
| ⚪ **悬浮球** | 单击暂停/恢复、拖动记忆位置、点击字幕卡固定不被覆盖、按译文长度动态展示 |
| 🖥 **常驻体验** | 系统托盘快捷菜单、全局快捷键（暂停/朗读开关/选区翻译）、开机自启 |
| 🔌 **本地 API** | `127.0.0.1:60830`——`/translate`、`/live`、`/state` 等，令牌保护，任意程序可集成 |
| 📱 **Android 端** | 手机端同款体验：本地流式识别、悬浮字幕、复制即翻 |

### 全局快捷键

<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>P</kbd> 暂停/恢复翻译 ·
<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>S</kbd> 开/关朗读 ·
<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>D</kbd> 翻译选中的文字

## 翻译引擎

- **免费（无 key）**：Google / Google2（公开接口）、自托管 Ollama / LMStudio / MTranServer / LibreTranslate
- **自带 key**：OpenAI 兼容、OpenRouter、DeepL、有道、百度

## 快速开始（Windows）

1. 从 [Releases](https://github.com/everything-ok/now/releases/latest) 下载
   **`Now-win-x64-withruntime.zip`**（完全独立运行；`Now-win-x64.exe` 需要 .NET 8 桌面运行时）
2. 运行 `Now.exe`。首次启动自动下载识别模型（约 200 MB），之后完全离线
3. 完成。对麦克风说话或复制文字，悬浮球显示"识别中"即在工作

详细使用说明：[`now/NOW-使用说明.md`](now/NOW-使用说明.md)

## 从源码构建

```bash
# Windows（WPF / .NET 8）
dotnet publish now/LiveCaptionsTranslator.csproj -c Release -r win-x64 --self-contained true

# 单元测试
dotnet test tests/LiveCaptionsTranslator.Tests/LiveCaptionsTranslator.Tests.csproj

# Android（Kotlin / Gradle）
cd android && ./gradlew assembleDebug
```

推送 `v*` 标签会触发 CI 自动构建 x64/arm64（含/不含运行时）四个变体并发布到 GitHub Release。

## 目录结构

| 目录 | 说明 |
|---|---|
| `now/` | Windows 桌面端（WPF / .NET 8） |
| `android/` | Android 端（Kotlin / sherpa-onnx） |
| `tests/` | .NET 单元测试（xUnit，279 个用例） |

## 许可

Apache-2.0，详见 [`now/LICENSE`](now/LICENSE)。
