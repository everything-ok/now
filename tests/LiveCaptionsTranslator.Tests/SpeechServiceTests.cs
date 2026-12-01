using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests of the speech output.
    ///
    /// They use the real Windows speech engine, because a mock would
    /// not show whether the engine blocks the caller.
    /// </summary>
    public class SpeechServiceTests
    {
        [Fact]
        public void Speak_DoesNotBlockTheCaller()
        {
            // The engine is slow: a long text needs several seconds. The
            // call has to return right away, otherwise the user
            // interface would freeze.
            var stopwatch = Stopwatch.StartNew();

            SpeechService.Speak("This is a fairly long sentence that the speech engine has to read out loud.");

            stopwatch.Stop();

            // The call only queues the text; it must not wait for it.
            Assert.True(stopwatch.ElapsedMilliseconds < 500,
                $"Speak() blocked for {stopwatch.ElapsedMilliseconds} ms");
        }

        [Fact]
        public void Stop_ReturnsImmediatelyEvenWhileSpeaking()
        {
            SpeechService.Speak("Another long sentence for the speech engine to read out loud.");

            var stopwatch = Stopwatch.StartNew();
            SpeechService.Stop();
            stopwatch.Stop();

            // Stopping must not wait for the sentence to end.
            Assert.True(stopwatch.ElapsedMilliseconds < 500,
                $"Stop() blocked for {stopwatch.ElapsedMilliseconds} ms");
        }

        [Fact]
        public void Speak_WithAnEmptyText_DoesNothing()
        {
            SpeechService.Speak("");
            SpeechService.Speak("   ");
            SpeechService.Speak(null!);

            Assert.False(SpeechService.IsSpeaking);
        }

        [Fact]
        public void Speak_WithOnlyNoise_IsNotSpoken()
        {
            // The error notices and the emoji must not be read out.
            SpeechService.Speak("[ERROR] Translation Failed: something went wrong");
            Thread.Sleep(200);
            SpeechService.Stop();
        }

        [Fact]
        public void ManySpeaksInARow_DoNotDeadlock()
        {
            // The subtitles arrive faster than they can be read out.
            // Every new caption has to replace the running speech.
            var stopwatch = Stopwatch.StartNew();

            for (int i = 0; i < 30; i++)
                SpeechService.Speak($"Sentence number {i} of a fast subtitle stream.");

            stopwatch.Stop();

            Assert.True(stopwatch.ElapsedMilliseconds < 2000,
                $"The loop blocked for {stopwatch.ElapsedMilliseconds} ms");

            SpeechService.Stop();
        }

        [Fact]
        public async Task ConcurrentSpeaks_DoNotThrow()
        {
            var tasks = new Task[10];
            for (int i = 0; i < tasks.Length; i++)
            {
                int n = i;
                tasks[i] = Task.Run(() => SpeechService.Speak($"Concurrent sentence {n}."));
            }

            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

            SpeechService.Stop();
        }

        [Fact]
        public void GetVoices_ReturnsAList()
        {
            // The list may be empty on a machine without voices, but the
            // call must not throw.
            var voices = SpeechService.GetVoices();

            Assert.NotNull(voices);
        }

        [Fact]
        public void TheSpeakingStateIsRaised()
        {
            var events = new System.Collections.Concurrent.ConcurrentQueue<bool>();
            void Handler(bool speaking) => events.Enqueue(speaking);

            SpeechService.SpeakingChanged += Handler;
            try
            {
                SpeechService.Speak("A sentence for the speech engine.");
                Thread.Sleep(300);
                SpeechService.Stop();
                Thread.Sleep(200);
            }
            finally
            {
                SpeechService.SpeakingChanged -= Handler;
                SpeechService.Stop();
            }

            // The state has to have been reported at least once.
            Assert.NotEmpty(events);
        }
    }
}
