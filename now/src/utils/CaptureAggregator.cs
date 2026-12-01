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

        /// <summary>
        /// Tokens that are routinely followed by a dot but never end a
        /// sentence. Without this list "See Mr. Smith" was cut into
        /// "See Mr." + "Smith", because the abbreviation looked like a
        /// finished word.
        /// </summary>
        private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
        {
            "mr", "mrs", "ms", "dr", "prof", "sr", "jr", "st", "mt",
            "no", "vs", "etc", "al", "inc", "ltd", "co", "corp", "dept",
            "est", "fig", "vol", "approx", "cf", "eg", "ie", "am", "pm",
            "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "sept",
            "oct", "nov", "dec", "mon", "tue", "tues", "wed", "thu", "thur",
            "thurs", "fri", "sat", "sun", "univ", "assn", "bros", "gov",
            "capt", "sgt", "lt", "col", "gen", "sen", "rep", "pres",
            "e.g", "i.e", "u.s", "u.k",
        };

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
            this.hardMaxChars = this.maxChunkChars * 4;
            this.clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>
        /// The hard limit for the buffer.
        ///
        /// The buffer is normally drained one chunk at a time, but a
        /// single huge fragment (a pasted document, a very long web
        /// page) would otherwise be appended in one go and stay in
        /// memory until the caller consumed it chunk by chunk. The
        /// buffer is therefore never allowed to grow past this limit;
        /// the overflow is dropped.
        /// </summary>
        private readonly int hardMaxChars;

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

            // The buffer must never grow past the hard limit, not even
            // for a single huge fragment.
            int room = hardMaxChars - pending.Length;
            if (room <= 0)
            {
                pending.Clear();
            }
            else if (fragment.Length > room)
            {
                pending.Append(fragment, 0, room);
            }
            else
            {
                pending.Append(fragment);
            }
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

            int length = Math.Min(pending.Length, maxChunkChars);
            string chunk = pending.ToString(0, length).Trim();
            pending.Remove(0, length);
            lastAppendUtc = clock();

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

                // "Mr." / "e.g." / "U.S." -> an abbreviation is not a
                // sentence end.
                if (IsAbbreviation(i))
                    continue;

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

        /// <summary>
        /// True when the dot at <paramref name="index"/> belongs to an
        /// abbreviation or an initialism instead of ending a sentence.
        /// </summary>
        private bool IsAbbreviation(int index)
        {
            // Collect the word that precedes the dot.
            int end = index;
            while (end > 0 && (char.IsLetter(pending[end - 1]) || pending[end - 1] == '.'))
                end--;
            if (end == index)
                return false;

            string word = pending.ToString(end, index - end);
            if (word.Length == 0)
                return false;

            // A single letter ("e." / "a.") is never a sentence end.
            if (word.Length == 1)
                return true;

            // "U.S." / "e.g." - an initialism, i.e. the word itself
            // contains a dot and every part is short.
            if (word.Contains('.'))
            {
                string[] parts = word.Split('.', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0 && parts.All(p => p.Length <= 2))
                    return true;
            }

            return Abbreviations.Contains(word);
        }
    }
}
