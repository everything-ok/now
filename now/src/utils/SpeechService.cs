using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;

using NAudio.Wave;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Reads the translation out loud.
    ///
    /// Two engines are available:
    ///
    ///   - the neural engine (Edge "read aloud" voices): natural voices,
    ///     native US or UK English pronunciation. Needs a network
    ///     connection; when it is unavailable the service falls back to
    ///     the local engine automatically.
    ///   - the Windows speech engine (SAPI): robotic, but always
    ///     available and fully offline.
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

        /// <summary>
        /// Returns the language the translation is made into.
        ///
        /// The application fills this in. The service itself does not
        /// know about the settings, so that it can be tested without
        /// the whole application.
        /// </summary>
        public static Func<string>? TargetLanguageProvider { get; set; }

        /// <summary>
        /// Returns the engine to speak with: "Edge" for the neural
        /// voices, "Local" for the Windows engine. Unset means local,
        /// which keeps the tests (and any other caller that does not
        /// know about the application) working without a network.
        /// </summary>
        public static Func<string>? EngineProvider { get; set; }

        /// <summary>
        /// Returns the accent preferred for English: "US" or "GB".
        /// Unset means US.
        /// </summary>
        public static Func<string>? AccentProvider { get; set; }

        private static string CurrentEngine => EngineProvider?.Invoke() ?? "Local";
        private static string CurrentAccent => AccentProvider?.Invoke() ?? "US";

        private static readonly object SyncRoot = new();
        private static SpeechSynthesizer? _synthesizer;
        private static string _activeVoice = string.Empty;

        /// <summary>
        /// True while the engine is speaking.
        ///
        /// The value is written on the thread pool and read by the user
        /// interface, so it is backed by a volatile field: without it
        /// the user interface could keep showing an outdated state.
        /// </summary>
        public static bool IsSpeaking => Volatile.Read(ref _isSpeaking) != 0;

        private static int _isSpeaking;

        /// <summary>
        /// The tick count of the moment the speech ended (or started
        /// again). Used for the echo guard below.
        /// </summary>
        private static long _speechEndedTickCount;

        /// <summary>
        /// True while a translation is being spoken - and for a short
        /// grace period after it ended.
        ///
        /// The grace period exists to break the echo loop: a translation
        /// read through the speakers is captured again by the loopback
        /// (or by an open microphone), recognised as new input,
        /// translated and spoken again - for ever. Dropping the
        /// recognitions that arrive while the engine speaks (and for a
        /// moment after, until the tail of the audio has left the
        /// recogniser) cuts that loop.
        /// </summary>
        public static bool IsOrRecentlySpeaking =>
            IsSpeaking ||
            Environment.TickCount64 - Volatile.Read(ref _speechEndedTickCount) < 900;

        /// <summary>
        /// Raised when the engine starts or stops speaking, so the UI can
        /// show the state.
        /// </summary>
        public static event Action<bool>? SpeakingChanged;

        /// <summary>
        /// The generation of the most recent speak request.
        /// </summary>
        private static long speakGeneration = 0;

        /// <summary>
        /// Sets the speaking state and notifies the listeners.
        /// </summary>
        private static void SetSpeaking(bool speaking)
        {
            int wanted = speaking ? 1 : 0;

            // Only the thread that changes the state may raise the
            // event, otherwise the listeners would be notified twice.
            if (Interlocked.Exchange(ref _isSpeaking, wanted) == wanted)
                return;

            if (!speaking)
                Volatile.Write(ref _speechEndedTickCount, Environment.TickCount64);

            SpeakingChanged?.Invoke(speaking);
        }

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
        ///
        /// Only the most recent text is spoken: the subtitles arrive
        /// faster than they can be read out loud, and a queue would make
        /// the engine recite stale sentences long after the conversation
        /// moved on. A new call therefore cancels the running speech.
        /// </summary>
        /// <param name="text">The text to read out.</param>
        /// <param name="voice">
        /// The name of the voice to use. Empty keeps the current one. A
        /// neural voice id ("...Neural") is spoken with the neural
        /// engine; an installed SAPI voice name is spoken locally.
        /// </param>
        /// <param name="rate">The speaking rate, from -10 to 10.</param>
        public static void Speak(string text, string? voice = null, int rate = 0)
        {
            string content = Clean(text);
            if (string.IsNullOrWhiteSpace(content))
                return;

            // The generation counter identifies the newest request. An
            // older worker that is still running notices that it is no
            // longer the current one and stops instead of continuing to
            // speak stale text.
            long generation = Interlocked.Increment(ref speakGeneration);

            SetSpeaking(true);

            Task.Run(async () =>
            {
                try
                {
                    await SpeakWorker(content, voice ?? string.Empty, rate, generation);
                }
                catch (Exception ex)
                {
                    Trace?.Invoke("speech failed: " + ex.Message);
                }
                finally
                {
                    // Only the newest request may clear the state:
                    // an older worker that was cancelled must not
                    // report "not speaking" while the new one is
                    // still running.
                    if (generation == speakGeneration)
                        SetSpeaking(false);
                }
            });
        }

        /// <summary>
        /// Decides which engine reads the text.
        ///
        /// The neural engine speaks when it is selected and the voice is
        /// either empty (auto) or a neural voice. A voice that is an
        /// installed SAPI voice is always spoken locally, whatever the
        /// engine setting says: the user picked that voice explicitly.
        /// </summary>
        private static bool ShouldUseEdge(string voice)
        {
            if (CurrentEngine != "Edge")
                return false;
            if (string.IsNullOrWhiteSpace(voice))
                return true;
            return EdgeTts.IsEdgeVoice(voice);
        }

        /// <summary>
        /// Speaks with the right engine, falling back to the local one
        /// when the neural engine cannot be reached (no network, service
        /// down, timeout).
        /// </summary>
        private static async Task SpeakWorker(string content, string voice, int rate, long generation)
        {
            if (ShouldUseEdge(voice))
            {
                string edgeVoice = EdgeTts.IsEdgeVoice(voice)
                    ? voice
                    : EdgeTts.ResolveAutoVoice(TargetLanguageProvider?.Invoke() ?? string.Empty, CurrentAccent);

                byte[]? mp3 = await EdgeTts.Synthesize(content, edgeVoice, rate);
                if (mp3 != null)
                {
                    // A newer request arrived while the synthesis was
                    // running: this text is stale and must not start.
                    if (generation != speakGeneration)
                        return;

                    await PlayEdgeAudio(mp3, generation);
                    Trace?.Invoke("speech: spoke \"" + content + "\" with " + edgeVoice);
                    return;
                }

                Trace?.Invoke("speech: neural engine unavailable, falling back to the local engine");
            }

            SpeakLocal(content, voice, rate, generation);
        }

        /// <summary>
        /// Plays synthesised MP3 audio through the default output device.
        ///
        /// The playback can be cut short by a newer request
        /// (<see cref="Stop"/> stops the player, which ends the wait).
        /// </summary>
        private static async Task PlayEdgeAudio(byte[] mp3, long generation)
        {
            var reader = new Mp3FileReader(new MemoryStream(mp3));
            var player = new WaveOutEvent();
            var finished = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackStopped += (s, e) => finished.TrySetResult(true);

            lock (playbackLock)
            {
                if (generation != speakGeneration)
                {
                    // Cancelled while the pipeline was being built.
                    player.Dispose();
                    reader.Dispose();
                    return;
                }
                _edgePlayer = player;
            }

            try
            {
                player.Init(reader);
                player.Play();

                // A generous ceiling as a safety net; the normal end is
                // the PlaybackStopped event.
                await finished.Task.WaitAsync(TimeSpan.FromMinutes(10));
            }
            finally
            {
                lock (playbackLock)
                {
                    if (_edgePlayer == player)
                        _edgePlayer = null;
                }
                player.Dispose();
                reader.Dispose();
            }
        }

        private static readonly object playbackLock = new();
        private static WaveOutEvent? _edgePlayer;

        /// <summary>
        /// Speaks with the local Windows speech engine.
        /// </summary>
        private static void SpeakLocal(string content, string voice, int rate, long generation)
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

                // The speaking itself must not hold the lock.
                //
                // Speak() blocks until the text was read out, and
                // holding the lock while it does would freeze the
                // whole application: Stop() needs the same lock, so
                // a new caption could not interrupt the running
                // speech until it had finished.
                lock (SyncRoot)
                {
                    if (generation != speakGeneration)
                        return;

                    // The old speech is stopped before the new one
                    // starts, so the user never hears both.
                    synthesizer.SpeakAsyncCancelAll();
                    synthesizer.SpeakAsync(content);
                }

                // The state is only cleared when the speech really
                // ended. Clearing it right after the call would
                // report "not speaking" while the engine is still
                // reading the sentence out.
                WaitForSpeechEnd(synthesizer, generation);

                Trace?.Invoke("speech: spoke \"" + content + "\"");
            }
            catch (Exception ex)
            {
                Trace?.Invoke("speech failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Waits until the engine finished reading the text out.
        ///
        /// The wait does not block the application: it only holds the
        /// worker thread of this request. The speech is interrupted by
        /// a newer request, and the wait then ends as well.
        /// </summary>
        private static void WaitForSpeechEnd(SpeechSynthesizer synthesizer, long generation)
        {
            // The state of the engine tells whether it is still
            // speaking. The wait has a timeout as a safety net, so a
            // stuck engine cannot hold the worker thread for ever.
            //
            // The timeout is generous: a long translation is read out
            // at about one sentence per second, and the engine may
            // still be busy when the text was handed over.
            DateTime deadline = DateTime.UtcNow.AddMinutes(10);

            while (synthesizer.State == SynthesizerState.Speaking)
            {
                // A newer request took over: the speech was cancelled
                // and there is nothing left to wait for.
                if (generation != speakGeneration)
                    return;

                // The engine got stuck. The wait ends, so the worker
                // thread is released and the state is not reported as
                // "speaking" for ever.
                if (DateTime.UtcNow > deadline)
                {
                    Trace?.Invoke("speech: timed out while waiting for the end");
                    return;
                }

                Thread.Sleep(50);
            }
        }

        /// <summary>
        /// Stops the current speech.
        ///
        /// The call does not block: the lock is only held for the short
        /// moment that the engine needs to be told to stop. A speech that
        /// is already running would otherwise hold the lock for the
        /// whole sentence, and the user could not interrupt it.
        /// </summary>
        public static void Stop()
        {
            // Invalidate the running request so that it does not
            // report the state after it was cancelled.
            Interlocked.Increment(ref speakGeneration);

            try
            {
                lock (SyncRoot)
                {
                    _synthesizer?.SpeakAsyncCancelAll();
                }
            }
            catch (Exception ex)
            {
                Trace?.Invoke("speech stop failed: " + ex.Message);
            }

            // The neural playback is stopped as well: stopping the
            // player raises PlaybackStopped, which releases the waiting
            // worker.
            try
            {
                WaveOutEvent? player;
                lock (playbackLock)
                {
                    player = _edgePlayer;
                }
                player?.Stop();
            }
            catch (Exception ex)
            {
                Trace?.Invoke("speech stop (neural) failed: " + ex.Message);
            }

            SetSpeaking(false);
        }

        /// <summary>
        /// Removes the parts of the translation that must not be spoken:
        /// the latency marker, the error notices and the emoji.
        /// </summary>
        private static string Clean(string text)
        {
            // A null text must not crash the caller: the translation
            // may be missing when the engine returned nothing.
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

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

        /// <summary>
        /// Returns the synthesizer, creating it if necessary.
        ///
        /// The creation is guarded by the lock: two threads could
        /// otherwise create two synthesizers, and only one of them would
        /// ever be used - while the other one would keep a handle on the
        /// speech engine.
        /// </summary>
        private static SpeechSynthesizer EnsureSynthesizer()
        {
            lock (SyncRoot)
            {
                if (_synthesizer != null)
                    return _synthesizer;

                var synthesizer = new SpeechSynthesizer();

                // Prefer a voice that matches the target language, otherwise
                // the default voice reads a foreign text with a wrong accent.
                string target = TargetLanguageProvider?.Invoke() ?? string.Empty;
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
}
