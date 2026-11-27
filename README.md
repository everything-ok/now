# Now

**本地离线语音识别 + 复制即翻的实时翻译工具**，Windows 与 Android 双端。

> 原名 LiveCaptions Translator。基于开源项目 [SakiRinn/LiveCaptions-Translator](https://github.com/SakiRinn/LiveCaptions-Translator)（Apache-2.0）修改。

## 目录结构

| 目录 | 说明 |
|---|---|
| `LiveCaptions-Translator-master/` | Windows 桌面端（WPF / .NET 8） |
| `android/` | Android 端（Kotlin / sherpa-onnx） |
| `tests/` | .NET 单元测试（xUnit） |

## 功能

### Windows 端

- **语音翻译**：麦克风或系统声音 → 本地 sherpa-onnx 流式识别（中英双语，离线）→ 翻译 API → 悬浮球字幕卡片
- **复制即翻**：复制任意文字自动翻译，字幕卡只显示译文
- **字幕卡固定**：点击卡片固定，不再自动消失、不被新译文覆盖
- **动态展示时长**：按译文行数累加（短句 4s，长文按行数增长，可配置每行秒数 / 最短 / 最长）
- **朗读译文**：Windows TTS 朗读翻译结果，语速与语音可调
- **悬浮球**：单击暂停/恢复，双击或右键打开 Fluent 配置面板，拖动记忆位置
- **本地 API**：`http://127.0.0.1:60830` 提供 `/translate`、`/selection`、`/live` 等端点
- **多引擎**：Google / Google2 / OpenAI 兼容 / Ollama / LMStudio / OpenRouter / DeepL / 有道 / 百度 / MTranServer / LibreTranslate

### Android 端

- 本地流式 ASR + 翻译 API + 悬浮字幕窗 + SQLite 历史
- 无障碍服务屏幕文字捕获
- 详见 [`android/README.md`](android/README.md)

## 快速开始（Windows）

```bash
# 构建
dotnet publish LiveCaptions-Translator-master/LiveCaptionsTranslator.csproj -c Release -r win-x64 --self-contained false

# 运行
LiveCaptions-Translator-master/bin/Release/net8.0-windows/win-x64/publish/Now.exe
```

启动即用，无需任何配置。识别模型首次运行会自动下载（约 200MB），之后完全离线。

详细说明见 [`LiveCaptions-Translator-master/NOW-使用说明.md`](LiveCaptions-Translator-master/NOW-使用说明.md)。

## 测试

```bash
dotnet test tests/LiveCaptionsTranslator.Tests/LiveCaptionsTranslator.Tests.csproj
```

## 许可

Apache-2.0，详见 [`LiveCaptions-Translator-master/LICENSE`](LiveCaptions-Translator-master/LICENSE)。
