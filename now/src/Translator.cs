using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;

using LiveCaptionsTranslator.apis;
using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator
{
    public enum AsrMode
    {
        // Windows Live Captions via UI Automation (Windows 11 22H2+).
        LiveCaptions,
        // Local sherpa-onnx streaming recognition (Windows 10 / fallback).
        LocalAsr,
    }

    public static class Translator
    {
        private static AutomationElement? window = null;
        private static Caption? caption = null;
        private static Setting? setting = null;

        // Concurrent queue: the LiveCaptions sync loop, the local ASR loop and
        // the window-capture callback all enqueue from different threads
        // while the translate loop dequeues. A plain Queue<T> is not thread
        // safe and would silently corrupt its internal array.
        private static readonly ConcurrentQueue<string> pendingTextQueue = new();
        private static readonly TranslationTaskQueue translationTaskQueue = new();
        private static readonly BlockingCollection<string> asrSentenceQueue = new();

        // ---- Real-time translation of the partial hypotheses --------------
        //
        // The local recognizer reports a new hypothesis several times per
        // second. Translating every one of them would flood the engine,
        // so the partial translations are throttled and the newest
        // hypothesis always replaces the pending one.
        private static readonly object partialTranslationLock = new();
        private static readonly PartialTranslationGate partialTranslationGate = new();
        private static CancellationTokenSource? partialTranslationTokenSource = new();
        private static CancellationToken partialTranslationToken =
            partialTranslationTokenSource.Token;

        public static AsrMode Mode { get; private set; } = AsrMode.LiveCaptions;

        public static AutomationElement? Window
        {
            get => window;
            set => window = value;
        }
        public static Caption? Caption => caption;
        public static Setting? Setting => setting;

        public static bool LogOnlyFlag { get; set; } = false;
        public static bool FirstUseFlag { get; set; } = false;

        public static event Action? TranslationLogged;

        static Translator()
        {
            try
            {
                window = LiveCaptionsHandler.LaunchLiveCaptions();
                LiveCaptionsHandler.FixLiveCaptions(Window);
                LiveCaptionsHandler.HideLiveCaptions(Window);
                Mode = AsrMode.LiveCaptions;
            }
            catch
            {
                // Windows Live Captions is not available (e.g. Windows 10).
                // Fall back to local sherpa-onnx speech recognition.
                window = null;
                Mode = AsrMode.LocalAsr;
            }

            if (!File.Exists(models.Setting.GetSettingsPath()))
                FirstUseFlag = true;

            caption = Caption.GetInstance();
            setting = Setting.Load();

            // The queue does not know about the history and about the
            // user interface; the application plugs them in.
            translationTaskQueue.OnCompleted = async (originalText, translatedText) =>
            {
                bool isOverwrite = await IsOverwrite(originalText);
                if (!isOverwrite)
                    await AddContexts();
                await Log(originalText, translatedText, isOverwrite);
            };
            translationTaskQueue.OnError = (title, message) =>
                SnackbarHost.Show(title, message, SnackbarType.Error, timeout: 2, closeButton: true);
        }

        public static void SyncLoop()
        {
            if (Mode == AsrMode.LocalAsr)
            {
                LocalAsrLoop();
                return;
            }

            int idleCount = 0;
            int syncCount = 0;

            while (true)
            {
                if (Window == null)
                {
                    Thread.Sleep(2000);
                    continue;
                }

                string fullText = string.Empty;
                try
                {
                    // Check LiveCaptions.exe still alive
                    var info = Window.Current;
                    var name = info.Name;
                    // Get the text recognized by LiveCaptions (10-20ms)
                    fullText = LiveCaptionsHandler.GetCaptions(Window);
                }
                catch (ElementNotAvailableException)
                {
                    Window = null;
                    continue;
                }
                if (string.IsNullOrEmpty(fullText))
                    continue;

                // Preprocess
                fullText = RegexPatterns.Acronym().Replace(fullText, "$1$2");
                fullText = RegexPatterns.AcronymWithWords().Replace(fullText, "$1 $2");
                fullText = RegexPatterns.PunctuationSpace().Replace(fullText, "$1 ");
                fullText = RegexPatterns.CJPunctuationSpace().Replace(fullText, "$1");
                // Note: For certain languages (such as Japanese), LiveCaptions excessively uses `\n`.
                // Replace redundant `\n` within sentences with comma or period.
                fullText = TextUtil.ReplaceNewlines(fullText, TextUtil.MEDIUM_THRESHOLD);

                // Prevent adding the last sentence from previous running to log cards
                // before the first sentence is completed.
                if (fullText.IndexOfAny(TextUtil.PUNC_EOS) == -1 && Caption.Contexts.Count > 0)
                    ClearContexts();

                // Get the last sentence.
                int lastEOSIndex;
                if (Array.IndexOf(TextUtil.PUNC_EOS, fullText[^1]) != -1)
                    lastEOSIndex = fullText[0..^1].LastIndexOfAny(TextUtil.PUNC_EOS);
                else
                    lastEOSIndex = fullText.LastIndexOfAny(TextUtil.PUNC_EOS);
                string latestCaption = fullText.Substring(lastEOSIndex + 1);

                // If the last sentence is too short, extend it by adding the previous sentence.
                // Note: LiveCaptions may generate multiple characters including EOS at once.
                if (lastEOSIndex > 0 && Encoding.UTF8.GetByteCount(latestCaption) < TextUtil.SHORT_THRESHOLD)
                {
                    lastEOSIndex = fullText[0..lastEOSIndex].LastIndexOfAny(TextUtil.PUNC_EOS);
                    latestCaption = fullText.Substring(lastEOSIndex + 1);
                }

                // `OverlayOriginalCaption`: The sentence to be displayed on Overlay Window.
                Caption.OverlayOriginalCaption = latestCaption;
                for (int historyCount = Math.Min(Setting.DisplaySentences, Caption.Contexts.Count);
                     historyCount > 0 && lastEOSIndex > 0;
                     historyCount--)
                {
                    lastEOSIndex = fullText[0..lastEOSIndex].LastIndexOfAny(TextUtil.PUNC_EOS);
                    Caption.OverlayOriginalCaption = fullText.Substring(lastEOSIndex + 1);
                }

                // `DisplayOriginalCaption`: The sentence to be displayed on Main Window.
                if (string.CompareOrdinal(Caption.DisplayOriginalCaption, latestCaption) != 0)
                {
                    Caption.DisplayOriginalCaption = latestCaption;
                    // If the last sentence is too long, truncate it when displayed.
                    Caption.DisplayOriginalCaption =
                        TextUtil.ShortenDisplaySentence(Caption.DisplayOriginalCaption, TextUtil.VERYLONG_THRESHOLD);
                }

                // Prepare for `OriginalCaption`. If Expanded, only retain the complete sentence.
                int lastEOS = latestCaption.LastIndexOfAny(TextUtil.PUNC_EOS);
                if (lastEOS != -1)
                    latestCaption = latestCaption.Substring(0, lastEOS + 1);
                // `OriginalCaption`: The sentence to be really translated.
                if (string.CompareOrdinal(Caption.OriginalCaption, latestCaption) != 0)
                {
                    Caption.OriginalCaption = latestCaption;

                    idleCount = 0;
                    if (Array.IndexOf(TextUtil.PUNC_EOS, Caption.OriginalCaption[^1]) != -1)
                    {
                        syncCount = 0;
                        pendingTextQueue.Enqueue(Caption.OriginalCaption);
                    }
                    else if (Encoding.UTF8.GetByteCount(Caption.OriginalCaption) >= TextUtil.SHORT_THRESHOLD)
                        syncCount++;
                }
                else
                    idleCount++;

                // `TranslateFlag` determines whether this sentence should be translated.
                // When `OriginalCaption` remains unchanged, `idleCount` +1; when `OriginalCaption` changes, `MaxSyncInterval` +1.
                if (syncCount > Setting.MaxSyncInterval ||
                    idleCount == Setting.MaxIdleInterval)
                {
                    syncCount = 0;
                    pendingTextQueue.Enqueue(Caption.OriginalCaption);
                }

                Thread.Sleep(25);
            }
        }

        // Consumes completed sentences produced by the local ASR engine and
        // feeds them into the same translation pipeline used by LiveCaptions.
        public static void LocalAsrLoop()
        {
            foreach (string sentence in asrSentenceQueue.GetConsumingEnumerable())
            {
                // The final sentence takes over the display. The partial
                // translation that may still be in flight has to be
                // cancelled, or it would overwrite the final translation
                // a moment later.
                CancelPartialTranslation();

                Caption.OriginalCaption = sentence;
                Caption.OverlayOriginalCaption = sentence;
                Caption.DisplayOriginalCaption = TextUtil.ShortenDisplaySentence(
                    sentence, TextUtil.VERYLONG_THRESHOLD);

                // For speech the original sentence helps the user follow
                // the conversation, so it stays visible.
                Caption.ShowOriginalCaption = true;

                pendingTextQueue.Enqueue(sentence);
            }
        }

        public static void EnqueueAsrSentence(string sentence)
        {
            // Echo guard: a translation read through the speakers is
            // captured again by the loopback or by an open microphone.
            // Feeding it back would translate the translation and speak
            // it again, for ever.
            if (SpeechService.IsOrRecentlySpeaking)
                return;

            // Breaths, clicks and background sounds come through as
            // fragments like "M." - translating them would flood the
            // caption, the history and the spoken channel with garbage.
            if (TextUtil.IsNoiseFragment(sentence))
                return;

            asrSentenceQueue.Add(sentence);
        }

        /// <summary>
        /// Shows the in-progress hypothesis of the local recognizer.
        ///
        /// The partial text is only displayed as the original caption: it
        /// is not translated. Translating every intermediate hypothesis
        /// would flood the translation engine with requests for text that
        /// is still being changed.
        /// </summary>
        public static void ShowAsrPartial(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            Caption.DisplayOriginalCaption = TextUtil.ShortenDisplaySentence(
                text, TextUtil.VERYLONG_THRESHOLD);
        }

        /// <summary>
        /// Translates the in-progress hypothesis of the local recognizer.
        ///
        /// The recognizer reports a new hypothesis several times per
        /// second. Translating every one of them would flood the engine
        /// with requests and the user would see the translation flicker
        /// between half-finished sentences. Three things keep it usable:
        ///
        ///   1. a minimum interval between two translations, so the
        ///      recognizer has to change noticeably before another
        ///      request is made,
        ///   2. the hypothesis must have grown, so a correction of the
        ///      tail does not trigger a new request,
        ///   3. the requests are serialised and the pending one is
        ///      replaced by the newest, so the translation on the screen
        ///      is always the newest hypothesis that was sent.
        ///
        /// The final sentence still goes through the regular pipeline, so
        /// the history only contains complete sentences.
        /// </summary>
        public static void EnqueueAsrPartial(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            // Echo guard, same as for the finished sentences: while the
            // engine reads a translation out loud, the recogniser hears
            // the translation and must not translate it again.
            if (SpeechService.IsOrRecentlySpeaking)
                return;

            // A one-letter hypothesis is not worth a translation
            // request, exactly like for the finished sentences.
            if (TextUtil.IsNoiseFragment(text))
                return;

            partialTranslationGate.Offer(text, Environment.TickCount64);
        }

        /// <summary>
        /// The loop that translates the partial hypotheses.
        ///
        /// It runs next to the other loops and only sends a request when
        /// a newer hypothesis arrived while the previous one was still
        /// being translated.
        /// </summary>
        public static async Task PartialTranslateLoop()
        {
            while (true)
            {
                string text = partialTranslationGate.Take();

                if (string.IsNullOrEmpty(text))
                {
                    Thread.Sleep(40);
                    continue;
                }

                try
                {
                    // The partial text is a fragment, not a complete
                    // sentence: it is translated without the context and
                    // without the code filter, because a half-finished
                    // sentence often looks like code.
                    string result = await TranslationService.Translate(text, null,
                        partialTranslationToken, skipCodeCheck: true);

                    // The recognizer may have moved on while the request
                    // was running. The translation of an outdated
                    // hypothesis must not overwrite the newer one.
                    if (!partialTranslationGate.IsCurrent(text))
                        continue;

                    if (string.IsNullOrWhiteSpace(result))
                        continue;

                    // The partial translation is shown as it is, without
                    // the "notice prefix" that the final translation
                    // carries: it is not a finished sentence yet.
                    Caption.DisplayTranslatedCaption = result;
                }
                catch (OperationCanceledException)
                {
                    // A newer hypothesis superseded this one.
                }
                catch (Exception)
                {
                    // A failed partial translation is not worth a
                    // message: the next hypothesis will try again.
                }
            }
        }

        /// <summary>
        /// Cancels the partial translation that is currently running.
        ///
        /// It is called when the recognizer reaches an endpoint: the
        /// final sentence takes over the display, and the partial
        /// translation must not overwrite it a moment later.
        /// </summary>
        private static void CancelPartialTranslation()
        {
            partialTranslationGate.Reset();

            try
            {
                partialTranslationTokenSource?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already released.
            }

            partialTranslationTokenSource?.Dispose();
            partialTranslationTokenSource = new CancellationTokenSource();
            partialTranslationToken = partialTranslationTokenSource.Token;
        }

        /// <summary>
        /// Translates arbitrary text (clipboard, selection, external API
        /// request) and shows the result in the main window.
        ///
        /// Unlike the speech and window-capture paths this does not feed
        /// the live caption state: the text is a one-off request, so the
        /// overlay is not touched and the text is not added to the running
        /// context.
        /// </summary>
        public static async Task<string> TranslateStandalone(
            string text, CancellationToken token = default, bool skipCodeCheck = false)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            string prepared = TranslationService.Prepare(text, skipCodeCheck);
            if (string.IsNullOrEmpty(prepared))
                return string.Empty;

            string result = await TranslationService.Translate(prepared, null, token, skipCodeCheck);
            return result;
        }

        // Entry point for window text capture: same pipeline as speech
        // (translate -> display -> history).
        //
        // Called from the capture poll thread, so every shared mutation must
        // be marshalled to the UI thread: WPF bindings raised from a
        // background thread throw "This type of CollectionView does not
        // support changes from a background thread" and can corrupt the
        // observable state.
        public static void EnqueueCapturedText(string text)
        {
            string line = text.Trim();
            if (line.Length == 0 || line.Length > 1000)
                return;

            var app = Application.Current;
            if (app == null)
                return;

            if (app.Dispatcher.CheckAccess())
                PublishCapturedText(line);
            else
                app.Dispatcher.BeginInvoke(new Action<string>(PublishCapturedText), line);
        }

        private static void PublishCapturedText(string line)
        {
            Caption.OriginalCaption = line;
            Caption.OverlayOriginalCaption = line;
            Caption.DisplayOriginalCaption = TextUtil.ShortenDisplaySentence(
                line, TextUtil.VERYLONG_THRESHOLD);

            // Captured window text is something the user is looking at
            // anyway, so only the translation is shown.
            Caption.ShowOriginalCaption = false;

            pendingTextQueue.Enqueue(line);
        }

        public static async Task TranslateLoop()
        {
            while (true)
            {
                // Check LiveCaptions.exe still alive (only in LiveCaptions mode)
                if (Mode == AsrMode.LiveCaptions && Window == null)
                {
                    Caption.DisplayTranslatedCaption = "[WARNING] LiveCaptions was unexpectedly closed, restarting...";
                    Window = LiveCaptionsHandler.LaunchLiveCaptions();
                    Caption.DisplayTranslatedCaption = "";
                }

                // Translate
                if (pendingTextQueue.TryDequeue(out string? originalSnapshot))
                {
                    if (LogOnlyFlag)
                    {
                        bool isOverwrite = await IsOverwrite(originalSnapshot);
                        await LogOnly(originalSnapshot, isOverwrite);
                        App.CaptureTrace("translate: logOnly (paused) -> " + originalSnapshot);
                    }
                    else
                    {
                        App.CaptureTrace("translate: start -> " + originalSnapshot);
                        translationTaskQueue.Enqueue(token => Task.Run(
                            () => Translate(originalSnapshot, token), token), originalSnapshot);
                    }
                }

                Thread.Sleep(40);
            }
        }

        public static async Task DisplayLoop()
        {
            while (true)
            {
                var (translatedText, isChoke) = translationTaskQueue.Output;

                if (LogOnlyFlag)
                {
                    Caption.TranslatedCaption = string.Empty;
                    Caption.DisplayTranslatedCaption = "[Paused]";
                    Caption.OverlayNoticePrefix = "[Paused]";
                    Caption.OverlayCurrentTranslation = string.Empty;
                }
                else if (!string.IsNullOrEmpty(RegexPatterns.NoticePrefix().Replace(
                             translatedText, string.Empty).Trim()) &&
                         string.CompareOrdinal(Caption.TranslatedCaption, translatedText) != 0)
                {
                    // Main page
                    Caption.TranslatedCaption = translatedText;
                    Caption.DisplayTranslatedCaption =
                        TextUtil.ShortenDisplaySentence(Caption.TranslatedCaption, TextUtil.VERYLONG_THRESHOLD);

                    // Overlay window
                    if (Caption.TranslatedCaption.Contains("[ERROR]") || Caption.TranslatedCaption.Contains("[WARNING]"))
                        Caption.OverlayCurrentTranslation = Caption.TranslatedCaption;
                    else
                    {
                        var match = RegexPatterns.NoticePrefixAndTranslation().Match(Caption.TranslatedCaption);
                        Caption.OverlayNoticePrefix = match.Groups[1].Value.Trim();
                        Caption.OverlayCurrentTranslation = match.Groups[2].Value.Trim();
                    }

                    // Read the translation out loud, so a long passage
                    // does not have to be read before it fades away.
                    SpeakIfEnabled(Caption.TranslatedCaption);
                }

                // If the original sentence is a complete sentence, choke for better visual experience.
                if (isChoke)
                    Thread.Sleep(720);
                Thread.Sleep(40);
            }
        }

        public static async Task<(string, bool)> Translate(string text, CancellationToken token = default)
        {
            string translatedText;
            bool isChoke = !string.IsNullOrEmpty(text)
                && Array.IndexOf(TextUtil.PUNC_EOS, text[^1]) != -1;

            try
            {
                var sw = Setting.MainWindow.LatencyShow ? Stopwatch.StartNew() : null;

                if (Setting.ContextAware && !TranslateAPI.IsLLMBased)
                {
                    // The context is sent as a prefix, but only the
                    // translation of the current sentence is returned.
                    // The previous implementation extracted the first
                    // 🔤...🔤 group from the translated string, which
                    // yielded the translation of the *context* and
                    // returned an empty string whenever the marker was
                    // missing.
                    translatedText = await TranslationService.Translate(
                        text, Caption.AwareContextsCaption, token);
                }
                else
                {
                    // TranslationService applies text sanitation, code
                    // filtering and smart language swapping on top of the
                    // raw API call.
                    translatedText = await TranslationService.Translate(text, token);
                }

                if (sw != null)
                {
                    sw.Stop();
                    translatedText = $"[{sw.ElapsedMilliseconds,4} ms] " + translatedText;
                }
            }
            catch (OperationCanceledException)
            {
                // The translation was superseded by a newer one: the
                // caller cancels the task and there is nothing to report.
                throw;
            }
            catch (Exception ex)
            {
                return ($"[ERROR] Translation Failed: {ex.Message}", isChoke);
            }

            return (translatedText, isChoke);
        }

        /// <summary>
        /// Speaks the translation when the spoken output is enabled.
        ///
        /// The error and warning notices are skipped: reading an error
        /// message out loud is noise, not information.
        /// </summary>
        private static void SpeakIfEnabled(string translatedText)
        {
            Setting? setting = Setting;
            if (setting == null || !setting.SpeechOutputEnabled)
                return;

            if (string.IsNullOrWhiteSpace(translatedText))
                return;

            if (translatedText.Contains("[ERROR]") || translatedText.Contains("[WARNING]"))
                return;

            // A fragment translated into another single fragment ("M."
            // -> "M。") must not interrupt the spoken channel either.
            if (TextUtil.IsNoiseFragment(translatedText))
                return;

            // Text the engine could not translate comes back unchanged.
            // Speaking it after the original was just heard (the user
            // spoke it into the microphone, or the speakers played it)
            // is an echo, not information - the tail of the echo loop.
            string spoken = translatedText.Trim();
            string original = Caption?.OriginalCaption?.Trim() ?? string.Empty;
            if (spoken.Length > 0 &&
                spoken.Equals(original, StringComparison.Ordinal))
                return;

            SpeechService.Speak(translatedText, setting.SpeechVoice, setting.SpeechRate);
        }

        public static async Task Log(string originalText, string translatedText,
            bool isOverwrite = false, CancellationToken token = default)
        {
            string targetLanguage, apiName;
            if (Setting != null)
            {
                targetLanguage = Setting.TargetLanguage;
                apiName = Setting.ApiName;
            }
            else
            {
                targetLanguage = "N/A";
                apiName = "N/A";
            }

            try
            {
                if (isOverwrite)
                    await SQLiteHistoryLogger.DeleteLastTranslation(token);
                await SQLiteHistoryLogger.LogTranslation(originalText, translatedText, targetLanguage, apiName);
                TranslationLogged?.Invoke();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                SnackbarHost.Show("[ERROR] Logging history failed.", ex.Message, SnackbarType.Error,
                    timeout: 2, closeButton: true);
            }
        }

        public static async Task LogOnly(string originalText,
            bool isOverwrite = false, CancellationToken token = default)
        {
            try
            {
                if (isOverwrite)
                    await SQLiteHistoryLogger.DeleteLastTranslation(token);
                await SQLiteHistoryLogger.LogTranslation(originalText, "N/A", "N/A", "LogOnly");
                TranslationLogged?.Invoke();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                SnackbarHost.Show("[ERROR] Logging history failed.", ex.Message, SnackbarType.Error,
                    timeout: 2, closeButton: true);
            }
        }

        public static async Task AddContexts(CancellationToken token = default)
        {
            var lastLog = await SQLiteHistoryLogger.LoadLastTranslation(token);
            if (lastLog == null)
                return;

            if (Caption != null)
            {
                // The queue drops the oldest entry itself once it is full,
                // so there is no need to dequeue here.
                Caption.Contexts.Enqueue(lastLog);
                Caption.OnPropertyChanged("DisplayLogCards");
                Caption.OnPropertyChanged("OverlayPreviousTranslation");            }
        }

        public static void ClearContexts()
        {
            Caption?.Contexts.Clear();

            Caption?.OnPropertyChanged("DisplayLogCards");
            Caption?.OnPropertyChanged("OverlayPreviousTranslation");
        }

        // If this text is too similar to the last one, overwrite it when logging.
        public static async Task<bool> IsOverwrite(string originalText, CancellationToken token = default)
        {
            string lastOriginalText = await SQLiteHistoryLogger.LoadLastSourceText(token);
            if (lastOriginalText == null)
                return false;

            int minLen = Math.Min(originalText.Length, lastOriginalText.Length);
            originalText = originalText.Substring(0, minLen);
            lastOriginalText = lastOriginalText.Substring(0, minLen);

            double similarity = TextUtil.Similarity(originalText, lastOriginalText);
            return similarity > TextUtil.SIM_THRESHOLD;
        }
    }
}
