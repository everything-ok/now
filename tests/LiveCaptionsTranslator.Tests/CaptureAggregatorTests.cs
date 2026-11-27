using Xunit;

using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Regression tests for the capture aggregator.
    ///
    /// The captured window content grows character by character while the
    /// user types. Without buffering, the app produced one translation per
    /// poll tick ("hONESTY IS THE" / "BEST POLICY IN E" / ...) instead of
    /// one translation per sentence.
    /// </summary>
    public class CaptureAggregatorTests
    {
        private static CaptureAggregator Create(DateTime now, out Func<DateTime> _)
        {
            DateTime current = now;
            Func<DateTime> clock = () => current;
            _ = clock;
            return new CaptureAggregator(
                maxChunkChars: 600,
                idleFlushMs: 1200,
                minChunkChars: 2,
                clock: clock);
        }

        [Fact]
        public void Fragments_AreNotEmittedUntilSentenceEnds()
        {
            DateTime now = DateTime.UtcNow;
            var agg = new CaptureAggregator(clock: () => now);

            // Simulate the poll ticks of a typing user.
            Assert.Null(agg.Append("hONESTY IS THE"));
            Assert.Null(agg.Append(" BEST POLICY IN E"));
            Assert.Null(agg.Append("VERY SITUATION OF"));

            string? chunk = agg.Append(" LIFE.");
            Assert.NotNull(chunk);
            Assert.Equal("hONESTY IS THE BEST POLICY IN EVERY SITUATION OF LIFE.", chunk);
        }

        [Fact]
        public void IdleFlush_EmitsPendingChunk()
        {
            DateTime now = DateTime.UtcNow;
            var agg = new CaptureAggregator(idleFlushMs: 1200, clock: () => now);

            Assert.Null(agg.Append("Water freezes at zero degrees"));
            Assert.Null(agg.FlushIfIdle()); // not idle yet

            now = now.AddMilliseconds(1500);
            string? chunk = agg.FlushIfIdle();
            Assert.NotNull(chunk);
            Assert.Equal("Water freezes at zero degrees", chunk);
            Assert.True(agg.IsEmpty);
        }

        [Fact]
        public void ChineseTerminator_FlushesImmediately()
        {
            DateTime now = DateTime.UtcNow;
            var agg = new CaptureAggregator(clock: () => now);

            Assert.Null(agg.Append("今天天气很好"));
            string? chunk = agg.Append("。");
            Assert.NotNull(chunk);
            Assert.Equal("今天天气很好。", chunk);
        }

        [Fact]
        public void Overflow_CapsChunkLength()
        {
            DateTime now = DateTime.UtcNow;
            var agg = new CaptureAggregator(maxChunkChars: 64, clock: () => now);

            string? chunk = null;
            for (int i = 0; i < 20 && chunk == null; i++)
                chunk = agg.Append("abcdefgh");

            Assert.NotNull(chunk);
            Assert.True(chunk.Length >= 64, $"chunk length was {chunk.Length}");
        }

        [Fact]
        public void Reset_DiscardsPending()
        {
            DateTime now = DateTime.UtcNow;
            var agg = new CaptureAggregator(clock: () => now);

            agg.Append("partial text");
            agg.Reset();
            Assert.True(agg.IsEmpty);
            Assert.Null(agg.FlushIfIdle());
        }

        [Fact]
        public void EmptyInput_IsIgnored()
        {
            DateTime now = DateTime.UtcNow;
            var agg = new CaptureAggregator(clock: () => now);

            Assert.Null(agg.Append(""));
            Assert.Null(agg.Append("   "));
            Assert.Null(agg.Append(null));
            Assert.True(agg.IsEmpty);
        }

        [Fact]
        public void MultipleSentences_AreEmittedSeparately()
        {
            DateTime now = DateTime.UtcNow;
            var agg = new CaptureAggregator(clock: () => now);

            // The first sentence is complete -> emitted right away.
            string? first = agg.Append("First sentence.");
            Assert.NotNull(first);
            Assert.Equal("First sentence.", first);

            // The tail stays buffered until it is complete too.
            Assert.Null(agg.Append(" Second"));
            string? second = agg.Append(" sentence.");
            Assert.NotNull(second);
            Assert.Equal("Second sentence.", second);
        }

        [Fact]
        public void DecimalNumber_DoesNotTerminateSentence()
        {
            DateTime now = DateTime.UtcNow;
            var agg = new CaptureAggregator(idleFlushMs: 1200, clock: () => now);

            // "3." is ambiguous - it may become "3.14". Nothing is emitted.
            Assert.Null(agg.Append("Pi is 3."));

            // "14" makes it a decimal number, still no sentence terminator.
            Assert.Null(agg.Append("14 exactly"));

            // The chunk is released once the user stops typing.
            now = now.AddMilliseconds(1500);
            string? chunk = agg.FlushIfIdle();
            Assert.NotNull(chunk);
            Assert.Equal("Pi is 3.14 exactly", chunk);
        }

        [Fact]
        public void DigitFollowedBySpace_EndsSentence()
        {
            DateTime now = DateTime.UtcNow;
            var agg = new CaptureAggregator(clock: () => now);

            // "3." followed by a space is a sentence end, not a decimal.
            // The buffer is split at the FIRST terminator, so "Pi is 3."
            // is emitted and "Exactly." stays buffered for the next chunk.
            string? chunk = agg.Append("Pi is 3. Exactly.");
            Assert.NotNull(chunk);
            Assert.Equal("Pi is 3.", chunk);

            now = now.AddMilliseconds(1500);
            string? tail = agg.FlushIfIdle();
            Assert.NotNull(tail);
            Assert.Equal("Exactly.", tail);
        }
    }
}
