using System.IO;
using System.Text.Json;
using System.Windows;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator
{
    public partial class App : Application
    {
        private static Mutex? instanceMutex;

        /// <summary>
        /// Guards the recognizer event handlers: they must be registered
        /// exactly once, even when the translation mode is switched back
        /// and forth.
        /// </summary>
        private static bool asrHandlersRegistered;

        /// <summary>
        /// Guards the audio source handler: it must be registered only
        /// once, no matter how often the local recognizer is started.
        /// </summary>
        private static bool asrSourceHandlerRegistered;

        App()
        {
            // Single instance guard: two instances would fight over setting.json
            // and run two capture/recognizer pipelines at once.
            instanceMutex = new Mutex(true, @"Global\Now.Translator.SingleInstance", out bool createdNew);
            if (!createdNew)
            {
                MessageBox.Show("Now 已在运行。", "Now");
                Shutdown();
                return;
            }
            GC.KeepAlive(instanceMutex);

            CrashLog("App starting (pid " + Environment.ProcessId + ")");
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                CrashLog("UnhandledException: " + e.ExceptionObject);
            TaskScheduler.UnobservedTaskException += (s, e) =>
                CrashLog("UnobservedTaskException: " + e.Exception);

            // Route the clipboard watcher's diagnostics into the crash log.
            ClipboardWatcher.Trace = CaptureTrace;
            GlobalHotkey.Trace = CaptureTrace;
            LocalApiServer.Trace = CaptureTrace;
            SpeechService.Trace = CaptureTrace;
            EdgeTts.Trace = CaptureTrace;
            TrayIcon.Trace = CaptureTrace;

            // The speech service needs the target language to pick a
            // matching voice, and the engine + accent decisions come
            // from the settings as well.
            SpeechService.TargetLanguageProvider = () => Translator.Setting?.TargetLanguage ?? string.Empty;
            SpeechService.EngineProvider = () => Translator.Setting?.SpeechEngine ?? "Local";
            SpeechService.AccentProvider = () => Translator.Setting?.SpeechAccent ?? "US";

            // POST /live pushes the text through the real caption pipeline
            // (context aware translation + caption update), so the live
            // behaviour can be exercised without an audio device.
            var liveLock = new SemaphoreSlim(1, 1);
            LocalApiServer.LiveTranslateRequested = async text =>
            {
                // The live pipeline stops translating while paused.
                bool wasPaused = Translator.LogOnlyFlag;
                if (wasPaused)
                    Translator.LogOnlyFlag = false;

                // Only one request at a time: the caption is a single
                // shared slot, so parallel requests would read each
                // other's result.
                await liveLock.WaitAsync();
                try
                {
                    // Remember the previous translation: the caption is a
                    // single slot and the original text is updated before
                    // the translation arrives. Waiting only for a
                    // non-empty translation would return the stale one.
                    string previous = Translator.Caption?.DisplayTranslatedCaption ?? "";

                    Translator.EnqueueCapturedText(text);

                    // The caption is updated asynchronously. Wait until the
                    // original caption reflects the request and a *new*
                    // translation is available.
                    string trimmed = text.Trim();
                    for (int i = 0; i < 150; i++)
                    {
                        await Task.Delay(100);

                        // OriginalCaption holds the untruncated text,
                        // DisplayOriginalCaption may be shortened.
                        string original = Translator.Caption?.OriginalCaption ?? "";
                        string translated = Translator.Caption?.DisplayTranslatedCaption ?? "";

                        bool originalMatches =
                            original.Length == 0 ||
                            original.Contains(trimmed) ||
                            trimmed.Contains(original);

                        bool translationChanged = !string.Equals(
                            translated, previous, StringComparison.Ordinal);

                        if (originalMatches && translationChanged &&
                            !string.IsNullOrWhiteSpace(translated))
                        {
                            return translated;
                        }
                    }
                    return "";
                }
                finally
                {
                    if (wasPaused)
                        Translator.LogOnlyFlag = true;
                    liveLock.Release();
                }
            };

            // Expose the runtime state over the local API so that the
            // feature status can be inspected without the UI.
            LocalApiServer.StateProvider = () =>
            {
                var setting = Translator.Setting;
                bool asrRunning = LocalAsrEngine.IsRunning;

                // The state is serialised by the JSON writer: the caption
                // and the language are arbitrary user text and would
                // otherwise break the JSON when they contain a quote or a
                // control character.
                var state = new
                {
                    mode = Translator.Mode == AsrMode.LocalAsr ? "LocalAsr" : "LiveCaptions",
                    paused = Translator.LogOnlyFlag,
                    asrRunning,
                    asrSource = setting?.AsrSource ?? "Mic",
                    clipboardWatch = setting?.ClipboardWatchEnabled == true,
                    selectionTranslate = setting?.SelectionTranslateEnabled == true,
                    localApi = setting?.LocalApiEnabled == true,
                    smartTranslate = setting?.SmartTranslateEnabled == true,
                    targetLanguage = setting?.TargetLanguage ?? "",
                    caption = Translator.Caption?.DisplayOriginalCaption ?? "",
                };

                return JsonSerializer.Serialize(state);
            };

            // Optional translation features (clipboard watch, local API).
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            Translator.Setting?.Save();

            // Optional translation features (clipboard watch, local API).
            Setting? initialSetting = Translator.Setting;
            if (initialSetting != null)
            {
                initialSetting.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == "ClipboardWatchEnabled" ||
                        e.PropertyName == "LocalApiEnabled" ||
                        e.PropertyName == "LocalApiPort")
                    {
                        TranslationFeatures.ApplySettings();
                    }
                    else if (e.PropertyName == "TranslateMode")
                    {
                        // The mode decides which pipelines run.
                        TranslationFeatures.ApplyVoicePipeline(initialSetting.VoiceEnabled);
                    }
                };
            }
            TranslationFeatures.ApplySettings();

            // The tray icon is the always-available control surface; it
            // lives on the UI thread, whose dispatcher pumps its messages.
            // If auto start is on, the Run value is rewritten with the
            // current executable path, so moving the exe cannot break it.
            if (initialSetting is { AutoStart: true })
                AutoStart.SetEnabled(true);
            Tray = new TrayIcon();

            Task.Run(() => Translator.SyncLoop());
            Task.Run(() => Translator.TranslateLoop());
            Task.Run(() => Translator.DisplayLoop());

            // The real-time translation of the partial hypotheses. It is
            // only useful when the local recognizer is running: the
            // Windows Live Captions already deliver the text in small
            // pieces, and the regular pipeline handles them.
            if (Translator.Mode == AsrMode.LocalAsr)
                Task.Run(() => Translator.PartialTranslateLoop());

            if (Translator.Mode == AsrMode.LocalAsr &&
                (initialSetting?.VoiceEnabled ?? true))
                StartLocalAsr();
        }

        private static void CrashLog(string message)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LiveCaptionsTranslator");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + Environment.NewLine);
            }
            catch
            {
            }
        }

        /// <summary>
        /// Diagnostic sink for the capture pipeline. When NOW_CAPTURE_LOG is
        /// set to a file path, every captured fragment is appended there so
        /// the capture behaviour can be verified end-to-end.
        /// </summary>
        public static void CaptureTrace(string message)
        {
            string? path = Environment.GetEnvironmentVariable("NOW_CAPTURE_LOG");
            if (string.IsNullOrEmpty(path))
                return;
            try
            {
                File.AppendAllText(path,
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine);
            }
            catch
            {
            }
        }

        internal static void StartLocalAsr()
        {
            // The handler is registered only once. StartLocalAsr is
            // called again whenever the translation mode switches back
            // to "voice", and every registration would rebuild the audio
            // device once per handler.
            if (!asrSourceHandlerRegistered)
            {
                asrSourceHandlerRegistered = true;
                Translator.Setting!.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == "AsrSource" && LocalAsrEngine.IsRunning)
                        LocalAsrEngine.SwitchAudioSource(Translator.Setting.AsrSource);
                };
            }

            Task.Run(() =>
            {
                string modelDir = LocalAsrEngine.DefaultModelDir;
                try
                {
                    if (!ModelDownloader.EnsureModel(modelDir))
                    {
                        CrashLog("Model download failed: " + modelDir);
                        SnackbarHost.Show("[ERROR] Model download failed.",
                            "Speech recognition model is not available.", SnackbarType.Error,
                            timeout: 8, closeButton: true);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    SnackbarHost.Show("[ERROR] Model download failed.", ex.Message, SnackbarType.Error,
                        timeout: 8, closeButton: true);
                    return;
                }

                try
                {
                    // The handlers are registered only once, so that
                    // switching the mode back and forth does not translate
                    // every sentence several times.
                    if (!asrHandlersRegistered)
                    {
                        asrHandlersRegistered = true;
                        LocalAsrEngine.PartialReceived += text =>
                        {
                            // The partial hypothesis is shown as the
                            // original caption and translated right
                            // away, so the user sees the translation
                            // while they are still speaking instead of
                            // after the sentence ended.
                            Translator.ShowAsrPartial(text);
                            Translator.EnqueueAsrPartial(text);
                        };
                        LocalAsrEngine.SentenceReceived += sentence =>
                            Translator.EnqueueAsrSentence(sentence);
                    }
                    LocalAsrEngine.Start(modelDir, Translator.Setting.AsrSource);
                }
                catch (Exception ex)
                {
                    CrashLog("Local speech recognition failed: " + ex);
                    SnackbarHost.Show("[ERROR] Local speech recognition failed.", ex.Message,
                        SnackbarType.Error, timeout: 8, closeButton: true);
                }
            });
        }

        /// <summary>
        /// The tray icon, so other surfaces (the floating ball, the hot
        /// keys) can refresh its tooltip when the state changes.
        /// </summary>
        internal static TrayIcon? Tray { get; private set; }

        private static void OnProcessExit(object? sender, EventArgs e)
        {
            Tray?.Dispose();
            Tray = null;

            TranslationFeatures.Shutdown();

            if (Translator.Mode == AsrMode.LocalAsr)
                LocalAsrEngine.Stop();

            // The settings are written with a delay, so a change that was
            // made shortly before the program was closed would be lost.
            // The pending write is forced here.
            Setting.FlushPendingSave();

            if (Translator.Window != null)
            {
                LiveCaptionsHandler.RestoreLiveCaptions(Translator.Window);
                LiveCaptionsHandler.KillLiveCaptions(Translator.Window);
            }
        }
    }
}
