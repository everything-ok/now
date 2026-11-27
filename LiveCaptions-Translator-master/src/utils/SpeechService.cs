using System.Collections.Generic;
using System.Linq;
using System.Speech.Synthesis;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Reads the translation out loud with the Windows speech engine.
    ///
    /// The floating ball shows the translation as text; for a long
    /// passage the user has to read it before it fades away. Speaking it
    /// removes that race.
    ///
    /// The synthesizer is created lazily and kept alive: constructing a
    /// <see cref="SpeechSynthesizer"/> costs a few hundred milliseconds,
    /// and doing that on every translation would be noticeable.
    /// </summary>
    public static class SpeechService
    {
        /// <summary>
        /// Diagnostic sink, wired to the application crash log.
        /// </summary>
        public static Action<string>? Trace { get; set; }

        private static readonly object SyncRoot = new();
        private static SpeechSynthesizer? _synthesizer;
        private static string _activeVoice = string.Empty;

        /// <summary>True while the engine is speaking.</summary>
        public static bool IsSpeaking { get; private set; }

        /// <summary>
        /// Raised when the engine starts or stops speaking, so the UI can
        /// show the state.
        /// </summary>
        public static event Action<bool>? SpeakingChanged;

        /// <summary>
        /// The names of the installed voices.
        /// </summary>
        public static IReadOnlyList<string> GetVoices()
        {
            lock (SyncRoot)
            {
                try
                {
                    var synthesizer = EnsureSynthesizer();
                    return synthesizer.GetInstalledVoices()
                        .Select(v => v.VoiceInfo.Name)
                        .ToList();
                }
                catch (Exception ex)
                {
                    Trace?.Invoke("speech: cannot list the voices: " + ex.Message);
                    return new List<string>();
                }
            }
        }

        /// <summary>
        /// Speaks the given text.
        ///
        /// The text is spoken on a background thread, so the caller is
        /// not blocked by the engine.
        /// </summary>
        /// <param name="text">The text to read out.</param>
        /// <param name="voice">
        /// The name of the voice to use. Empty keeps the current one.
        /// </param>
        /// <param name="rate">The speaking rate, from -10 to 10.</param>
        public static void Speak(string text, string? voice = null, int rate = 0)
        {
            string content = Clean(text);
            if (string.IsNullOrWhiteSpace(content))
                return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                lock (SyncRoot)
                {
                    try
                    {
                        var synthesizer = EnsureSynthesizer();

                        if (!string.IsNullOrWhiteSpace(voice) &&
                            voice != _activeVoice &&
                            synthesizer.GetInstalledVoices().Any(v => v.VoiceInfo.Name == voice))
                        {
                            synthesizer.SelectVoice(voice);
                            _activeVoice = voice;
                        }

                        synthesizer.Rate = Math.Clamp(rate, -10, 10);
                        synthesizer.Speak(content);
                        Trace?.Invoke("speech: spoke \"" + content + "\"");
                    }
                    catch (Exception ex)
                    {
                        Trace?.Invoke("speech failed: " + ex.Message);
                    }
                    finally
                    {
                        IsSpeaking = false;
                        SpeakingChanged?.Invoke(false);
                    }
                }
            });

            IsSpeaking = true;
            SpeakingChanged?.Invoke(true);
        }

        /// <summary>
        /// Stops the current speech.
        /// </summary>
        public static void Stop()
        {
            lock (SyncRoot)
            {
                try
                {
                    _synthesizer?.Pause();
                }
                catch (Exception ex)
                {
                    Trace?.Invoke("speech stop failed: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Removes the parts of the translation that must not be spoken:
        /// the latency marker, the error notices and the emoji.
        /// </summary>
        private static string Clean(string text)
        {
            string result = RegexPatterns.NoticePrefix().Replace(text, string.Empty);

            // The latency marker ("[  42 ms] ") is debug information.
            int marker = result.IndexOf("] ");
            if (result.StartsWith("[") && marker > 0 && marker < 20)
                result = result[(marker + 2)..];

            result = result.Replace("🔤", string.Empty)
                           .Replace("[ERROR]", string.Empty)
                           .Replace("[WARNING]", string.Empty)
                           .Replace("[Paused]", string.Empty)
                           .Trim();

            return result;
        }

        private static SpeechSynthesizer EnsureSynthesizer()
        {
            if (_synthesizer != null)
                return _synthesizer;

            var synthesizer = new SpeechSynthesizer();

            // Prefer a voice that matches the target language, otherwise
            // the default voice reads a foreign text with a wrong accent.
            string target = Translator.Setting?.TargetLanguage ?? string.Empty;
            if (target.StartsWith("zh", System.StringComparison.OrdinalIgnoreCase))
            {
                var chinese = synthesizer.GetInstalledVoices()
                    .FirstOrDefault(v => v.VoiceInfo.Culture.Name.StartsWith("zh",
                        System.StringComparison.OrdinalIgnoreCase));
                if (chinese != null)
                    synthesizer.SelectVoice(chinese.VoiceInfo.Name);
            }
            else if (target.StartsWith("en", System.StringComparison.OrdinalIgnoreCase))
            {
                var english = synthesizer.GetInstalledVoices()
                    .FirstOrDefault(v => v.VoiceInfo.Culture.Name.StartsWith("en",
                        System.StringComparison.OrdinalIgnoreCase));
                if (english != null)
                    synthesizer.SelectVoice(english.VoiceInfo.Name);
            }

            _activeVoice = synthesizer.Voice?.Name ?? string.Empty;
            _synthesizer = synthesizer;
            return _synthesizer;
        }
    }
}
