# Now (Android)

对标桌面版 Now 的 Android MVP：**麦克风 → 本地流式语音识别（sherpa-onnx）→ 翻译 API → 主界面字幕 + 悬浮字幕窗 + SQLite 历史记录**，并新增**屏幕文字捕获**（无障碍服务）。纯本地识别，不依赖 Google Play services。

> 2026-11-24 更新：应用更名为 **Now**（包名 com.now.translator）；新增屏幕文字捕获（无障碍服务实时读取前台应用新增文字→过滤代码行→实时翻译）；安装方式有变（新包名），旧版 LiveCaptions Translator 需先卸载。

## 功能

- **MainActivity**：开始/停止识别；partial 原文（灰色斜体小字）实时显示；最终原文 + 译文大字显示；最近 3 条字幕卡片；底部入口：设置 / 历史 / 悬浮字幕开关。
- **ASR**：sherpa-onnx `OnlineRecognizer` 流式识别，模型为 `sherpa-onnx-streaming-zipformer-small-bilingual-zh-en-2023-02-16`（int8，中英双语，约 50MB，直接打包在 `app/src/main/assets/asr-model/`，无需联网下载模型）。开启 endpoint 检测：规则 2（非静音后静音 ≥1.4s）判定一句话说完，回调完整句子进入翻译队列；说话过程中持续回调 partial 结果。麦克风权限动态申请。
- **翻译**（`TranslationClient`，OkHttp，超时 15s，失败返回 `[ERROR] ...`）：
  - `Google`：`clients5.google.com/translate_a/t`（dict-chrome-ex 免费接口）
  - `Google2`：`dictionaryextension-pa.googleapis.com/v1/dictionaryExtensionData`（Chrome 词典扩展接口，带 x-referer 头）
  - `OpenAI`：OpenAI 兼容 `/chat/completions`，baseURL/key/model 可配，系统提示词模板可配（`%s` = 目标语言），user 消息用 `🔤 ... 🔤` 包裹（与桌面版一致），自动剥离 `<think>...</think>`
  - `Ollama`：`/api/chat`，baseURL/model 可配
  - `DeepL`：`api-free.deepl.com/v2/translate`，`DeepL-Auth-Key` 鉴权
- **悬浮字幕 OverlayService**：前台服务 + `TYPE_APPLICATION_OVERLAY` 无边框半透明黑底悬浮窗，显示最近 1–3 句（设置里可配），可拖动，`FLAG_NOT_FOCUSABLE | FLAG_NOT_TOUCH_MODAL`，不抢焦点、窗外触摸穿透。
- **历史 HistoryActivity**：SQLite 记录 原文/译文/时间/引擎，列表展示、菜单清空、导出 CSV（`ACTION_CREATE_DOCUMENT`，UTF-8 带 BOM，Excel 打开中文不乱码）。
- **设置 SettingsActivity**：引擎选择、各引擎参数（key/baseURL/model）、源/目标语言、悬浮窗句数、LLM 提示词模板；SharedPreferences 存储；DayNight 深色主题跟随系统。

## 构建

依赖：JDK 21（已放在 `tools/jdk21/`，由 `gradle.properties` 的 `org.gradle.java.home` 指定）、Android SDK（platforms 34 / build-tools 34）。

```bash
cd android
./tools/gradle/bin/gradle.bat assembleDebug
# 产物：app/build/outputs/apk/debug/app-debug.apk
```

无需 Gradle wrapper（直接使用 `tools/gradle/` 里的 Gradle 8.10.2）。仓库走阿里云镜像（见 `settings.gradle`），sherpa-onnx AAR 为本地依赖（`app/libs/sherpa-onnx-2.0.3.aar`，来自 GitHub releases v2.0.3）。

## 安装运行

```bash
adb install -r app/build/outputs/apk/debug/app-debug.apk
adb shell am start -n com.now.translator/com.livecaptions.translator.MainActivity
```

已在华为 Mate 30 Pro（LIO-AL00，arm64-v8a，Android 10）验证。

## 屏幕文字捕获（无障碍服务）

功能：自动读取**前台应用新增的文字**（聊天新消息、文档新增段落等，含代码行过滤），实时送翻译管线（与语音共享翻译引擎/悬浮窗/历史）。

开启方式（二选一）：
1. App 内：设置 → “屏幕文字捕获” → **去开启** → 系统无障碍设置 → 找到 Now → 开启服务。
2. adb（调试）：

说明：
- 开启后首次读取的内容作为基线不翻译，只翻译**新增**文字（避免刷屏）。
- 代码行（函数/语句/标识符特征）自动过滤不翻译。
- 华为设备上用 adb 方式开启可能被系统自动回收，建议用 App 内按钮手动开启（一次性）。

## 华为设备悬浮窗授权路径

设置 → 特殊应用权限（或“应用 → 本应用 → 权限”）→ **悬浮窗**（显示在其他应用上层）→ 允许。
App 内点击“悬浮字幕”会直接跳转到本应用的系统悬浮窗授权页（`ACTION_MANAGE_OVERLAY_PERMISSION` + package URI），EMUI/鸿蒙均可正常到达；若跳转失败，按上面路径手动开启。

## 已知取舍

- ASR 运行在 MainActivity 内（MVP），Activity 被杀即停止；悬浮窗只负责展示最近字幕。
- 模型 int8 量化（约 50MB）直接进 APK，首次冷启动加载约数秒。
- 仅打包 arm64-v8a。
