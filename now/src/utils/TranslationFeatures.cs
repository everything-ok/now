using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator
{
    /// <summary>
    /// Owns the optional translation features that sit beside the main
    /// capture pipeline:
    ///
    ///   - clipboard watching  ("copy = translate", CopyTranslator)
    ///   - selection translation (hotkey driven, CopyTranslator / pot)
    ///   - local HTTP API      (external invocation, pot)
    ///   - the translation mode (text only / voice only / both)
    ///
    /// Keeping them in one place means the rest of the app never has to
    /// know whether a given feature is enabled.
    /// </summary>
    public static class TranslationFeatures
    {
        private static ClipboardWatcher? _clipboardWatcher;
        private static LocalApiServer? _apiServer;
        private static GlobalHotkey? _selectionHotkey;
        private static GlobalHotkey? _pauseHotkey;
        private static GlobalHotkey? _speechHotkey;

        /// <summary>
        /// Raised when the translation mode changed, so the UI can refresh
        /// its indicators.
        /// </summary>
        public static event Action<models.TranslateMode>? ModeChanged;

        /// <summary>
        /// Applies the current settings: starts and stops the clipboard
        /// watcher, the selection hotkey and the HTTP API accordingly.
        /// </summary>
        public static void ApplySettings()
        {
            Setting? setting = Translator.Setting;
            if (setting == null)
                return;

            ApplyClipboardWatch(setting.ClipboardWatchEnabled);
            ApplySelectionHotkey(setting.SelectionTranslateEnabled);
            ApplyLocalApi(setting.LocalApiEnabled, setting.LocalApiPort);
            ApplyGlobalHotkeys();
        }

        /// <summary>
        /// Registers the always-on global hotkeys:
        ///
        ///   Ctrl+Alt+P  pause / resume the translation
        ///   Ctrl+Alt+S  toggle the spoken output
        ///   Ctrl+Alt+D  translate the current selection (opt-in)
        /// </summary>
        private static void ApplyGlobalHotkeys()
        {
            ApplyHotkey(ref _pauseHotkey, GlobalHotkey.ModControl | GlobalHotkey.ModAlt,
                GlobalHotkey.VK_P, TogglePauseByHotkey, "Ctrl+Alt+P");
            ApplyHotkey(ref _speechHotkey, GlobalHotkey.ModControl | GlobalHotkey.ModAlt,
                GlobalHotkey.VK_S, ToggleSpeechByHotkey, "Ctrl+Alt+S");
        }

        /// <summary>
        /// Registers one global hotkey, replacing whatever was
        /// registered before. A hotkey another app already owns is not
        /// fatal: the message tells the user which one was lost.
        /// </summary>
        private static void ApplyHotkey(
            ref GlobalHotkey? field, uint modifiers, uint key, Action onPress, string label)
        {
            if (field != null)
                return;   // already registered, hotkeys are always on

            field = new GlobalHotkey(modifiers, key);
            field.Pressed += () =>
            {
                try
                {
                    onPress();
                }
                catch (Exception ex)
                {
                    App.CaptureTrace("hotkey " + label + " failed: " + ex.Message);
                }
            };
            if (!field.Start())
            {
                field.Dispose();
                field = null;
                ShowSnack($"[WARNING] 全局快捷键 {label} 注册失败，可能已被占用。", SnackbarType.Warning);
            }
        }

        private static void TogglePauseByHotkey()
        {
            Translator.LogOnlyFlag = !Translator.LogOnlyFlag;
            if (Translator.LogOnlyFlag)
                SpeechService.Stop();
            App.Tray?.UpdateTooltip();
            ShowSnack(Translator.LogOnlyFlag ? "已暂停翻译" : "已恢复翻译", SnackbarType.Info);
        }

        private static void ToggleSpeechByHotkey()
        {
            if (Translator.Setting == null)
                return;
            Translator.Setting.SpeechOutputEnabled = !Translator.Setting.SpeechOutputEnabled;
            if (!Translator.Setting.SpeechOutputEnabled)
                SpeechService.Stop();
            ShowSnack(Translator.Setting.SpeechOutputEnabled ? "已开启朗读" : "已关闭朗读", SnackbarType.Info);
        }

        /// <summary>
        /// Switches the translation mode and starts or stops the pipelines
        /// that belong to it.
        ///
        /// Voice mode needs the local recognizer, text mode does not, and
        /// running a recognizer that nothing consumes only wastes CPU.
        /// </summary>
        public static void ApplyMode(models.TranslateMode mode)
        {
            Setting? setting = Translator.Setting;
            if (setting == null)
                return;

            if (setting.TranslateMode == mode)
                return;

            setting.TranslateMode = mode;
            ApplyVoicePipeline(mode != models.TranslateMode.Text);
            ModeChanged?.Invoke(mode);
        }

        /// <summary>
        /// Cycles through the modes: text -> voice -> both -> text.
        /// </summary>
        public static models.TranslateMode CycleMode()
        {
            Setting? setting = Translator.Setting;
            if (setting == null)
                return models.TranslateMode.Both;

            models.TranslateMode next = setting.TranslateMode switch
            {
                models.TranslateMode.Text => models.TranslateMode.Voice,
                models.TranslateMode.Voice => models.TranslateMode.Both,
                _ => models.TranslateMode.Text,
            };

            ApplyMode(next);
            return next;
        }

        /// <summary>
        /// Starts or stops the speech recognizer.
        /// </summary>
        public static void ApplyVoicePipeline(bool enabled)
        {
            if (Translator.Mode != AsrMode.LocalAsr)
                return;

            if (enabled)
            {
                if (LocalAsrEngine.IsRunning)
                    return;
                App.StartLocalAsr();
            }
            else
            {
                if (LocalAsrEngine.IsRunning)
                    LocalAsrEngine.Stop();
            }
        }

        private static void ApplyClipboardWatch(bool enabled)
        {
            if (enabled)
            {
                if (_clipboardWatcher != null)
                    return;

                _clipboardWatcher = new ClipboardWatcher();
                _clipboardWatcher.TextCopied += OnClipboardTextCopied;
                _clipboardWatcher.Start();
            }
            else
            {
                if (_clipboardWatcher == null)
                    return;

                _clipboardWatcher.TextCopied -= OnClipboardTextCopied;
                _clipboardWatcher.Stop();
                _clipboardWatcher.Dispose();
                _clipboardWatcher = null;
            }
        }

        /// <summary>
        /// Registers the global hotkey that translates the current
        /// selection: Ctrl+Alt+D.
        /// </summary>
        private static void ApplySelectionHotkey(bool enabled)
        {
            if (enabled)
            {
                if (_selectionHotkey != null)
                    return;

                _selectionHotkey = new GlobalHotkey(
                    GlobalHotkey.ModControl | GlobalHotkey.ModAlt, GlobalHotkey.VK_D);
                _selectionHotkey.Pressed += OnSelectionHotkeyPressed;
                if (!_selectionHotkey.Start())
                {
                    // Another app already owns the combination.
                    _selectionHotkey.Dispose();
                    _selectionHotkey = null;
                    ShowSnack("[WARNING] 全局快捷键 Ctrl+Alt+D 注册失败，可能已被占用。", SnackbarType.Warning);
                }
            }
            else
            {
                if (_selectionHotkey == null)
                    return;

                _selectionHotkey.Pressed -= OnSelectionHotkeyPressed;
                _selectionHotkey.Stop();
                _selectionHotkey.Dispose();
                _selectionHotkey = null;
            }
        }

        private static async void OnSelectionHotkeyPressed()
        {
            try
            {
                if (Translator.Setting is not { TextEnabled: true })
                    return;

                string selected = await SelectionReader.ReadAsync();
                if (string.IsNullOrWhiteSpace(selected))
                {
                    ShowSnack("未读取到选中的文字。", SnackbarType.Info);
                    return;
                }

                await TranslateStandalone(selected);
            }
            catch (Exception ex)
            {
                App.CaptureTrace("selection error: " + ex.Message);
            }
        }

        private static void ApplyLocalApi(bool enabled, int port)
        {
            if (enabled)
            {
                if (_apiServer != null && _apiServer.IsRunning)
                    return;

                _apiServer?.Dispose();
                _apiServer = new LocalApiServer();
                _apiServer.TranslateRequested += OnApiTranslate;
                _apiServer.ConfigRequested += OnApiConfig;

                if (_apiServer.Start(port))
                {
                    App.CaptureTrace("Local API server listening on port " + _apiServer.Port);
                    App.CaptureTrace("Local API token: " + _apiServer.AccessToken);
                    ShowSnack($"本地 API 已启动: http://127.0.0.1:{_apiServer.Port}", SnackbarType.Success);
                    ShowSnack($"访问令牌: {_apiServer.AccessToken}", SnackbarType.Info);
                }
                else
                {
                    ShowSnack($"[ERROR] 本地 API 启动失败，端口 {port}~{port + 19} 可能均被占用。", SnackbarType.Error);
                    _apiServer.Dispose();
                    _apiServer = null;
                }
            }
            else
            {
                if (_apiServer == null)
                    return;

                _apiServer.Dispose();
                _apiServer = null;
            }
        }

        /// <summary>
        /// Handles newly copied text: sanitises it and shows the
        /// translation, exactly like CopyTranslator's "copy = translate".
        /// </summary>
        private static void OnClipboardTextCopied(string text)
        {
            try
            {
                // In voice mode the clipboard is not watched: only speech
                // should be translated.
                if (Translator.Setting is not { TextEnabled: true })
                    return;

                string sanitized = TextSanitizer.Sanitize(text);
                if (string.IsNullOrWhiteSpace(sanitized))
                    return;

                // Ignore very short payloads: they are usually file paths,
                // IDs or accidental copies.
                if (sanitized.Length < 2)
                    return;

                App.CaptureTrace("clipboard: " + sanitized.Substring(0, Math.Min(120, sanitized.Length)));

                Task.Run(async () => await TranslateStandalone(sanitized));
            }
            catch (Exception ex)
            {
                App.CaptureTrace("clipboard error: " + ex.Message);
            }
        }

        /// <summary>
        /// Translates a standalone piece of text and shows the result in
        /// the main window, the overlay and the history.
        /// </summary>
        private static async Task TranslateStandalone(string text, bool skipCodeCheck = false)
        {
            string result = await Translator.TranslateStandalone(text, skipCodeCheck: skipCodeCheck);
            if (string.IsNullOrWhiteSpace(result))
                return;

            await ShowStandaloneResult(text, result);
        }

        /// <summary>
        /// Translates a standalone piece of text and shows the result.
        /// </summary>
        /// <param name="text">The text to translate.</param>
        /// <param name="skipCodeCheck">
        /// Set when the caller has already removed the code lines itself.
        /// The code detector works per line, so applying it to a whole
        /// block would let one code-like line discard everything.
        /// </param>
        public static async Task TranslateStandaloneText(string text, bool skipCodeCheck = false) =>
            await TranslateStandalone(text, skipCodeCheck: skipCodeCheck);

        private static async Task<string> OnApiTranslate(string text)
        {
            return await Translator.TranslateStandalone(text);
        }


        private static void OnApiConfig()
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                var window = new SettingWindow();
                window.Show();
                // A window shown from a background entry point (the local
                // API) does not receive the foreground by itself and can
                // end up minimized; force it up.
                window.Activate();
                if (window.WindowState == WindowState.Minimized)
                    window.WindowState = WindowState.Normal;
            }));
        }

        /// <summary>
        /// Publishes a standalone translation result to the main window and
        /// the history.
        /// </summary>
        private static async Task ShowStandaloneResult(string original, string translated)
        {
            var app = Application.Current;
            if (app == null)
                return;

            await app.Dispatcher.InvokeAsync(async () =>
            {
                Caption caption = Translator.Caption!;
                caption.OriginalCaption = original;
                caption.DisplayOriginalCaption = TextUtil.ShortenDisplaySentence(original, TextUtil.VERYLONG_THRESHOLD);
                caption.TranslatedCaption = translated;
                caption.DisplayTranslatedCaption = TextUtil.ShortenDisplaySentence(translated, TextUtil.VERYLONG_THRESHOLD);
                caption.OverlayOriginalCaption = original;
                caption.OverlayCurrentTranslation = translated;

                // The user copied this text, so they already know what it
                // said. Showing the original next to the translation only
                // takes space and pushes the translation out of view.
                caption.ShowOriginalCaption = false;

                // Read the translation out loud when the spoken output is
                // enabled. The copy path does not go through the caption
                // pipeline, so it has to trigger the speech itself.
                if (Translator.Setting is { SpeechOutputEnabled: true })
                    SpeechService.Speak(translated,
                        Translator.Setting.SpeechVoice,
                        Translator.Setting.SpeechRate);

                try
                {
                    await Translator.Log(original, translated);
                }
                catch
                {
                    // History logging must never break the clipboard flow.
                }
            });
        }

        private static void ShowSnack(string message, SnackbarType type)
        {
            ShowMessage(message, type);
        }

        /// <summary>
        /// Shows a short message to the user.
        /// </summary>
        public static void ShowMessage(string message, SnackbarType type = SnackbarType.Info)
        {
            var app = Application.Current;
            if (app == null)
                return;

            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    SnackbarHost.Show(message, type: type, timeout: 3, closeButton: true);
                }
                catch
                {
                }
            }));
        }

        public static void Shutdown()
        {
            ApplyClipboardWatch(false);
            ApplySelectionHotkey(false);
            ApplyLocalApi(false, 60830);

            if (_pauseHotkey != null)
            {
                _pauseHotkey.Stop();
                _pauseHotkey.Dispose();
                _pauseHotkey = null;
            }
            if (_speechHotkey != null)
            {
                _speechHotkey.Stop();
                _speechHotkey.Dispose();
                _speechHotkey = null;
            }
        }
    }
}
