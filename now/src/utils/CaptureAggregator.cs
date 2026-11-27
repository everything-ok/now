using System.Text;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Buffers captured fragments and emits complete, translatable chunks.
    ///
    /// Problem this solves: a window text blob grows character by character
    /// while the user types. Extracting "new text" on every 500 ms poll
    /// yields fragments such as "hONESTY IS THE" / "BEST POLICY IN E" /
    /// "VERY SITUATION OF" / "LIFE." - four translations of four broken
    /// sentences instead of one translation of one sentence.
    ///
    /// Strategy: accumulate new fragments into a pending buffer. Emit the
    /// buffer when it looks "finished":
    ///   - it ends with a sentence terminator (。！？.!?… etc.), or
    ///   - it has been idle for <see cref="IdleFlushMs"/>, or
    ///   - it grew beyond <see cref="MaxChunkChars"/> (avoid unbounded growth).
    ///
    /// The class is deliberately free of any UI dependency so it can be
    /// unit-tested deterministically.
    /// </summary>
    public sealed class CaptureAggregator
    {
        private const string SentenceTerminators = "。！？!?…；;";
        private const char AsciiTerminator = '.';

        private readonly StringBuilder pending = new();
        private readonly int maxChunkChars;
        private readonly int idleFlushMs;
        private readonly int minChunkChars;
        private readonly Func<DateTime> clock;

        private DateTime lastAppendUtc = DateTime.MinValue;

        public CaptureAggregator(
            int maxChunkChars = 600,
            int idleFlushMs = 1200,
            int minChunkChars = 2,
            Func<DateTime>? clock = null)
        {
            this.maxChunkChars = Math.Max(32, maxChunkChars);
            this.idleFlushMs = Math.Max(100, idleFlushMs);
            this.minChunkChars = Math.Max(1, minChunkChars);
            this.clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>Number of characters currently buffered.</summary>
        public int PendingLength => pending.Length;

        /// <summary>True when nothing is buffered.</summary>
        public bool IsEmpty => pending.Length == 0;

        /// <summary>
        /// Appends newly observed text. Returns the chunk that should be
        /// translated now, or null when more text is expected.
        /// </summary>
        public string? Append(string? fragment)
        {
            if (string.IsNullOrWhiteSpace(fragment))
                return FlushIfIdle();

            pending.Append(fragment);
            lastAppendUtc = clock();

            // Hard limit: never let the buffer grow without bound.
            if (pending.Length >= maxChunkChars)
                return TakeAll();

            // A complete sentence is ready immediately. When the fragment
            // contains several sentences we must split at the *first*
            // terminator, otherwise the tail would be swallowed.
            int terminatorIndex = FindTerminatorIndex();
            if (terminatorIndex >= 0)
            {
                string ready = pending.ToString(0, terminatorIndex + 1).Trim();
                pending.Remove(0, terminatorIndex + 1);
                lastAppendUtc = clock();
                if (ready.Length < minChunkChars)
                    return null;
                return ready;
            }

            return null;
        }

        /// <summary>
        /// Call on every poll tick. Returns the buffered chunk when it has
        /// been idle long enough (the user stopped typing), otherwise null.
        /// </summary>
        public string? FlushIfIdle()
        {
            if (pending.Length == 0)
                return null;
            if (lastAppendUtc == DateTime.MinValue)
                return null;
            if ((clock() - lastAppendUtc).TotalMilliseconds < idleFlushMs)
                return null;
            return TakeAll();
        }

        /// <summary>Discards the buffer without emitting anything.</summary>
        public void Reset()
        {
            pending.Clear();
            lastAppendUtc = DateTime.MinValue;
        }

        private string? TakeAll()
        {
            if (pending.Length == 0)
                return null;

            string chunk = pending.ToString().Trim();
            pending.Clear();
            lastAppendUtc = DateTime.MinValue;

            if (chunk.Length < minChunkChars)
                return null;
            return chunk;
        }

        /// <summary>
        /// Index of the first sentence terminator in the buffer, or -1.
        ///
        /// An ASCII '.' only terminates a sentence when it is NOT part of a
        /// decimal number ("3.14") and NOT an abbreviation marker.
        ///
        /// A '.' that is currently the LAST character of the buffer is
        /// ambiguous: it may be the end of "3." (a number still being typed)
        /// or the end of "Life." (a finished sentence). We resolve this by
        /// waiting: the terminator is only reported once the buffer grew
        /// past the dot and the following character turned out to be a digit.
        /// </summary>
        private int FindTerminatorIndex()
        {
            for (int i = 0; i < pending.Length; i++)
            {
                char c = pending[i];
                if (SentenceTerminators.Contains(c))
                    return i;

                if (c != AsciiTerminator)
                    continue;

                bool digitBefore = i > 0 && char.IsDigit(pending[i - 1]);
                bool digitAfter = i + 1 < pending.Length && char.IsDigit(pending[i + 1]);

                // "3.14" -> the dot belongs to the number.
                if (digitBefore && digitAfter)
                    continue;

                // "Mr." / "e.g." -> a single letter before the dot is an
                // abbreviation, not a sentence end.
                if (i > 0 && char.IsLetter(pending[i - 1]))
                {
                    int run = 0;
                    int j = i - 1;
                    while (j >= 0 && char.IsLetter(pending[j]))
                    {
                        run++;
                        j--;
                    }
                    if (run == 1)
                        continue;
                }

                // A digit directly before the dot ("3.") may still turn into
                // a decimal number once the next characters arrive. Only
                // report it as a terminator when the next character is
                // known and is not a digit.
                if (digitBefore)
                {
                    if (i + 1 >= pending.Length)
                        return -1;   // ambiguous - wait for more text
                    if (!char.IsWhiteSpace(pending[i + 1]))
                        continue;
                }

                return i;
            }

            return -1;
        }
    }
}
