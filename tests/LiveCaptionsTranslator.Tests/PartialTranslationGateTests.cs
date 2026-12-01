using System.Collections.Generic;
using System.Threading;

using LiveCaptionsTranslator.models;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests of the gate that decides when an in-progress speech
    /// hypothesis should be translated.
    ///
    /// The recognizer reports a new hypothesis several times per second.
    /// The gate makes sure that the translation engine is not flooded and
    /// that the translation on the screen is always the newest one.
    /// </summary>
    public class PartialTranslationGateTests
    {
        [Fact]
        public void TheFirstHypothesis_IsAccepted()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 0 };

            Assert.True(gate.Offer("hello", 1000));
            Assert.Equal("hello", gate.Take());
        }

        [Fact]
        public void AnEmptyHypothesis_IsRejected()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 0 };

            Assert.False(gate.Offer("", 1000));
            Assert.False(gate.Offer("   ", 1000));
            Assert.False(gate.Offer(null, 1000));
            Assert.Equal(string.Empty, gate.Take());
        }

        [Fact]
        public void AHypothesis_WithinTheMinimumInterval_IsRejected()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 700 };

            Assert.True(gate.Offer("hello", 1000));
            Assert.Equal("hello", gate.Take());

            // 100 ms later: too soon for another request.
            Assert.False(gate.Offer("hello world", 1100));
            Assert.Equal(string.Empty, gate.Take());
        }

        [Fact]
        public void AHypothesis_AfterTheMinimumInterval_IsAccepted()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 700 };

            Assert.True(gate.Offer("hello", 1000));
            Assert.Equal("hello", gate.Take());

            Assert.True(gate.Offer("hello world", 1800));
            Assert.Equal("hello world", gate.Take());
        }

        [Fact]
        public void AShorterHypothesis_IsRejected()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 0 };

            Assert.True(gate.Offer("hello world", 1000));
            Assert.Equal("hello world", gate.Take());

            // The recognizer revised the tail of the sentence and the
            // hypothesis got shorter. Translating it again would only
            // cost a request.
            Assert.False(gate.Offer("hello", 2000));
            Assert.Equal(string.Empty, gate.Take());
        }

        [Fact]
        public void ANewerHypothesis_ReplacesThePendingOne()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 0 };

            Assert.True(gate.Offer("hel", 1000));
            Assert.True(gate.Offer("hello", 2000));

            // Only the newest hypothesis is translated.
            Assert.Equal("hello", gate.Take());
        }

        [Fact]
        public void Take_EmptiesThePendingHypothesis()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 0 };

            gate.Offer("hello", 1000);
            Assert.Equal("hello", gate.Take());
            Assert.Equal(string.Empty, gate.Take());
            Assert.False(gate.HasPending);
        }

        [Fact]
        public void IsCurrent_IsFalse_WhileANewerHypothesisIsWaiting()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 0 };

            gate.Offer("hello", 1000);
            string text = gate.Take();

            // Nothing newer arrived: the translation of "hello" is still
            // the current one.
            Assert.True(gate.IsCurrent(text));

            // A newer hypothesis arrived while the request was running.
            gate.Offer("hello world", 2000);
            Assert.False(gate.IsCurrent(text));
        }

        [Fact]
        public void Reset_DiscardsThePendingHypothesis()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 0 };

            gate.Offer("hello", 1000);
            gate.Reset();

            Assert.Equal(string.Empty, gate.Take());
            Assert.False(gate.HasPending);
        }

        [Fact]
        public void Reset_AllowsAShorterHypothesisAgain()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 0 };

            gate.Offer("hello world", 1000);
            gate.Take();

            // The gate is reset at the endpoint of an utterance.
            gate.Reset();

            // The next utterance starts from scratch, so a short
            // hypothesis is accepted again.
            Assert.True(gate.Offer("hi", 2000));
            Assert.Equal("hi", gate.Take());
        }

        [Fact]
        public void TheCounters_ReportWhatWasAcceptedAndRejected()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 700 };

            gate.Offer("hello", 1000);
            gate.Offer("hello world", 1100);
            gate.Offer("hi", 5000);

            Assert.Equal(1, gate.AcceptedCount);
            Assert.Equal(2, gate.RejectedCount);
        }

        [Fact]
        public void ConcurrentOffers_DoNotCorruptTheGate()
        {
            var gate = new PartialTranslationGate { MinimumIntervalMs = 0 };
            var threads = new List<Thread>();

            for (int i = 0; i < 8; i++)
            {
                var thread = new Thread(() =>
                {
                    for (int j = 0; j < 200; j++)
                        gate.Offer("text " + j, j * 10);
                });
                threads.Add(thread);
                thread.Start();
            }

            foreach (var thread in threads)
                thread.Join();

            // The gate must still be usable: it holds exactly one
            // hypothesis, and taking it twice does not return it twice.
            gate.Offer("final", 1000000);
            string taken = gate.Take();
            Assert.NotEqual(string.Empty, taken);
            Assert.Equal(string.Empty, gate.Take());
        }
    }
}
