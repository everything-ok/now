using System;

namespace LiveCaptionsTranslator.models
{
    /// <summary>
    /// Decides when an in-progress speech hypothesis should be translated.
    ///
    /// The local recognizer reports a new hypothesis several times per
    /// second. Translating every one of them would flood the translation
    /// engine with requests for text that is still being changed, and the
    /// screen would flicker between half-finished sentences.
    ///
    /// The gate applies three rules:
    ///
    ///   1. a minimum interval between two translations, so the
    ///      recognizer has to change noticeably before another request is
    ///      made,
    ///   2. the hypothesis must have grown, so a correction of the tail
    ///      does not trigger a new request,
    ///   3. only the newest hypothesis is kept: a hypothesis that arrives
    ///      while another one is still being translated replaces it.
    ///
    /// The class is free of any WPF or sherpa type so that it can be
    /// tested on its own.
    /// </summary>
    public class PartialTranslationGate
    {
        private readonly object gateLock = new();

        /// <summary>
        /// The hypothesis that is waiting to be translated.
        /// </summary>
        private string pendingText = string.Empty;

        /// <summary>
        /// The hypothesis that was taken last.
        ///
        /// It is kept so that the translation loop can tell whether the
        /// hypothesis it sent is still the newest one.
        /// </summary>
        private string takenText = string.Empty;

        /// <summary>
        /// True when a hypothesis is waiting to be translated.
        /// </summary>
        private bool pending;

        /// <summary>
        /// The length of the last hypothesis that was accepted.
        /// </summary>
        private int lastAcceptedLength;

        /// <summary>
        /// The timestamp of the last accepted hypothesis.
        /// </summary>
        private long lastAcceptedTick;

        /// <summary>
        /// The minimum time between two accepted hypotheses, in
        /// milliseconds.
        /// </summary>
        public long MinimumIntervalMs { get; set; } = 700;

        /// <summary>
        /// The number of hypotheses that were accepted.
        /// </summary>
        public int AcceptedCount { get; private set; }

        /// <summary>
        /// The number of hypotheses that were rejected.
        /// </summary>
        public int RejectedCount { get; private set; }

        /// <summary>
        /// Offers a new hypothesis to the gate.
        /// </summary>
        /// <param name="text">The hypothesis reported by the recognizer.</param>
        /// <param name="nowTick">
        /// The current time in milliseconds. It is passed in so that the
        /// gate can be tested without waiting.
        /// </param>
        /// <returns>
        /// True when the hypothesis was accepted and should be translated.
        /// False when it was rejected.
        /// </returns>
        public bool Offer(string? text, long nowTick)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string trimmed = text.Trim();

            lock (gateLock)
            {
                // The hypothesis has to grow. A recognizer that revises
                // the tail of a sentence produces a text that is not
                // longer than the previous one, and translating it again
                // would only cost a request.
                if (trimmed.Length < lastAcceptedLength)
                {
                    RejectedCount++;
                    return false;
                }

                if (nowTick - lastAcceptedTick < MinimumIntervalMs)
                {
                    RejectedCount++;
                    return false;
                }

                lastAcceptedLength = trimmed.Length;
                lastAcceptedTick = nowTick;
                AcceptedCount++;

                // Only the newest hypothesis is kept. The one that was
                // waiting is replaced, so the translation that is sent
                // is always the most recent one.
                pendingText = trimmed;
                pending = true;
                return true;
            }
        }

        /// <summary>
        /// Takes the hypothesis that is waiting to be translated.
        /// </summary>
        /// <returns>
        /// The hypothesis, or an empty string when nothing is waiting.
        /// </returns>
        public string Take()
        {
            lock (gateLock)
            {
                if (!pending)
                    return string.Empty;

                pending = false;
                string text = pendingText;
                pendingText = string.Empty;

                // The hypothesis that was sent is remembered: a newer
                // one may arrive while the translation is running, and
                // the translation of the old one must then be dropped.
                takenText = text;
                return text;
            }
        }

        /// <summary>
        /// True when a hypothesis is waiting to be translated.
        /// </summary>
        public bool HasPending
        {
            get
            {
                lock (gateLock)
                    return pending;
            }
        }

        /// <summary>
        /// True when the given text is still the one that is waiting.
        ///
        /// The translation loop uses this to discard a translation whose
        /// hypothesis was already replaced while the request was running.
        /// </summary>
        public bool IsCurrent(string? text)
        {
            lock (gateLock)
            {
                // A hypothesis that is still waiting was sent after the
                // text that is being checked, so the text is outdated.
                if (pending)
                    return false;

                return string.Equals(takenText, text, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Throws away the pending hypothesis and forgets the growth rule.
        ///
        /// It is called when the recognizer reaches an endpoint: the final
        /// sentence takes over, and the next utterance starts from
        /// scratch.
        /// </summary>
        public void Reset()
        {
            lock (gateLock)
            {
                pending = false;
                pendingText = string.Empty;
                takenText = string.Empty;
                lastAcceptedLength = 0;
                lastAcceptedTick = 0;
            }
        }
    }
}
