using System;

using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator.models
{
    /// <summary>
    /// Extracts the translation of the current sentence from a raw engine
    /// answer that was sent together with a context prefix.
    ///
    /// The context-aware path asks the engine to translate
    /// "{context}\n🔤 {sentence} 🔤" and needs only the translation of the
    /// sentence back. Engines behave differently: some keep the marker
    /// pair, some drop it, some merge everything into one line. The
    /// previous implementation always took the first marker group, which
    /// returned the translation of the *context* - and returned an empty
    /// string whenever the marker was missing, which silently blanked the
    /// caption.
    ///
    /// This class has no dependencies so that it can be unit tested.
    /// </summary>
    public static class SentenceExtractor
    {
        /// <summary>
        /// Returns the translation of the current sentence.
        /// </summary>
        /// <param name="raw">Raw answer of the translation engine.</param>
        /// <param name="original">The sentence that was sent for translation.</param>
        public static string Extract(string raw, string original)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            string cleaned = raw.Replace("🔤", "").Trim();

            // 1. The marker survived: take the group between the markers.
            var match = RegexPatterns.TargetSentence().Match(raw);
            if (match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
                return match.Groups[1].Value.Trim();

            // 2. The markers are gone but the original sentence is still
            //    at the end: drop everything that came before it.
            if (!string.IsNullOrWhiteSpace(original) &&
                cleaned.EndsWith(original, StringComparison.Ordinal))
            {
                cleaned = cleaned[..^original.Length].Trim();
            }

            // 3. The context was sent as a separate line: the current
            //    sentence is the last one.
            int lastNewLine = cleaned.LastIndexOf('\n');
            if (lastNewLine >= 0 && lastNewLine < cleaned.Length - 1)
                cleaned = cleaned[(lastNewLine + 1)..].Trim();

            // 4. Nothing could be split off: the cleaned answer is the
            //    best guess. An empty string would blank the caption.
            return cleaned;
        }
    }
}
