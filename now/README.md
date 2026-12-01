<div align="center">

<img src="src/LiveCaptions-Translator.ico" width="96" height="96" alt="Now"/>

# Now — Windows 桌面端

**本地离线语音识别 + 复制即翻 + 神经语音朗读的实时翻译悬浮球**

[![CI/CD Pipeline](https://github.com/everything-ok/now/actions/workflows/dotnet-build.yml/badge.svg)](https://github.com/everything-ok/now/actions/workflows/dotnet-build.yml)
[![Latest Release](https://img.shields.io/github/v/release/everything-ok/now)](https://github.com/everything-ok/now/releases/latest)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)
![License](https://img.shields.io/badge/license-Apache--2.0-green)

</div>

---

本目录是 **Now 的 Windows 桌面端**（WPF / .NET 8）。项目总览见[仓库根 README](../README.zh-CN.md)，
详细使用说明见 [`NOW-使用说明.md`](NOW-使用说明.md)。

## 功能一览

- **实时语音翻译**：麦克风 / 系统声音 → sherpa-onnx 本地流式识别（中英双语、离线）→ 边说边出译文
- **复制即翻**：复制任意文字（Ctrl+C）自动翻译；代码行过滤、PDF 硬换行合并
- **神经语音朗读**：Edge 神经语音（美音 / 英音 / 中文声库），语速可调，断网自动回退 Windows 本地引擎
- **悬浮球**：单击暂停/恢复、拖动记忆位置、字幕卡可固定、按译文长度动态展示
- **系统托盘**：右键快捷菜单（暂停 / 朗读 / 复制即翻译 / 开机自启 / 历史 / 退出）
- **全局快捷键**：`Ctrl+Alt+P` 暂停/恢复 · `Ctrl+Alt+S` 朗读开关 · `Ctrl+Alt+D` 选区翻译
- **本地 HTTP API**：`127.0.0.1:60830`（令牌保护），可被任意程序集成
- **多翻译引擎**：Google / Google2（免 key）、OpenAI 兼容、Ollama、LMStudio、OpenRouter、DeepL、有道、百度、MTranServer、LibreTranslate
- **历史记录**：SQLite 存储，可查看、搜索、删除
- **开机自启**：托盘菜单或配置面板“高级选项”中开启

## 下载

从 [Releases](https://github.com/everything-ok/now/releases/latest) 下载：

| 文件 | 说明 |
|---|---|
| `Now-win-x64-withruntime.exe` | 完全独立运行（推荐） |
| `Now-win-x64.exe` | 需要已安装 .NET 8 桌面运行时 |
| `Now-win-arm64*.exe` | ARM64 设备对应版本 |

首次启动自动下载语音识别模型（约 200 MB），之后完全离线。

## 构建

```bash
dotnet publish LiveCaptionsTranslator.csproj -c Release -r win-x64 --self-contained true
dotnet test ../tests/LiveCaptionsTranslator.Tests/LiveCaptionsTranslator.Tests.csproj
```

## 致谢与许可

基于 [SakiRinn/LiveCaptions-Translator](https://github.com/SakiRinn/LiveCaptions-Translator)（Apache-2.0）修改。
语音识别来自开源的 [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)。
许可证：Apache-2.0（见 [LICENSE](LICENSE)）。
