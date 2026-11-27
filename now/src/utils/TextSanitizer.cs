using System.Text;
using System.Text.RegularExpressions;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Text normalisation helpers shared by every capture path
    /// (clipboard, window capture, speech recognition).
    ///
    /// The single most valuable trick here comes from CopyTranslator:
    /// text copied out of a PDF or a narrow web column arrives with a
    /// hard line break in the middle of every sentence. Feeding that
    /// straight to a translator produces garbage, because the line break
    /// is interpreted as a sentence boundary.
    ///
    /// <see cref="Sanitize"/> therefore re-joins wrapped lines before the
    /// text ever reaches the translation API.
    /// </summary>
    public static class TextSanitizer
    {
        // A line that ends without sentence punctuation and whose next line
        // starts with a lower-case letter (or a CJK character) was almost
        // certainly wrapped, not ended.
        private static readonly Regex TrailingWhitespace =
            new(@"[ \t　]+$", RegexOptions.Compiled);

        private static readonly Regex LeadingWhitespace =
            new(@"^[ \t　]+", RegexOptions.Compiled);

        /// <summary>
        /// Removes the artefacts that make copied text hard to translate.
        /// </summary>
        /// <param name="text">Raw text, typically from the clipboard.</param>
        /// <param name="maxLineLength">
        /// Lines longer than this are treated as hard-wrapped and joined.
        /// PDF columns are usually 60-80 characters wide.
        /// </param>
        public static string Sanitize(string? text, int maxLineLength = 80)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');

            // Collapse runs of blank lines: they only add noise.
            normalized = Regex.Replace(normalized, "\n{3,}", "\n\n");

            string[] lines = normalized.Split('\n');
            var sb = new StringBuilder();
            bool inCodeBlock = false;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = LeadingWhitespace.Replace(lines[i], "").TrimEnd();
                string trimmed = line.Trim();

                // Keep fenced code blocks verbatim - joining their lines
                // would destroy the code.
                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    inCodeBlock = !inCodeBlock;
                    AppendLine(sb, line);
                    continue;
                }

                if (inCodeBlock)
                {
                    AppendLine(sb, line);
                    continue;
                }

                if (trimmed.Length == 0)
                {
                    // Blank line = paragraph break. Keep at most one.
                    if (sb.Length > 0 && !EndsWithNewline(sb))
                        sb.Append('\n');
                    continue;
                }

                // Decide whether this line continues the previous one.
                bool isHeading = trimmed.StartsWith("#", StringComparison.Ordinal);
                bool isBullet = trimmed.StartsWith("-", StringComparison.Ordinal)
                                || trimmed.StartsWith("*", StringComparison.Ordinal)
                                || Regex.IsMatch(trimmed, @"^\d+[\.\)]\s");
                bool isTableRow = trimmed.Contains('|') && trimmed.Count(c => c == '|') >= 2;

                if (sb.Length > 0 && !EndsWithNewline(sb) && !isHeading && !isBullet && !isTableRow)
                {
                    bool previousEndsSentence = EndsWithSentencePunctuation(sb);
                    bool nextStartsLowercase = StartsLikeContinuation(trimmed);

                    if (previousEndsSentence)
                    {
                        // The previous line was a complete sentence; start a
                        // new paragraph rather than gluing them together.
                        sb.Append('\n');
                    }
                    else if (nextStartsLowercase || PreviousLooksWrapped(sb, maxLineLength))
                    {
                        // Wrapped line: join with a space (or nothing for CJK).
                        AppendJoin(sb, trimmed);
                    }
                    else
                    {
                        sb.Append('\n');
                    }
                }

                sb.Append(line);
                sb.Append('\n');
            }

            string result = sb.ToString().Trim('\n');

            // Merge the lines that were joined into paragraphs back into
            // readable sentences.
            result = Regex.Replace(result, @"\n(?=[a-z])", " ");
            result = Regex.Replace(result, @"\n(?=[一-鿿])", string.Empty);

            return result.Trim();
        }

        private static void AppendLine(StringBuilder sb, string line)
        {
            sb.Append(line);
            sb.Append('\n');
        }

        private static bool EndsWithNewline(StringBuilder sb) =>
            sb.Length > 0 && sb[^1] == '\n';

        /// <summary>
        /// True when the text so far ends with sentence punctuation.
        /// </summary>
        private static bool EndsWithSentencePunctuation(StringBuilder sb)
        {
            for (int i = sb.Length - 1; i >= 0 && i >= sb.Length - 3; i--)
            {
                char c = sb[i];
                if (char.IsWhiteSpace(c))
                    continue;
                return c is '.' or '!' or '?' or '。' or '！' or '？' or '…' or ';' or '；';
            }
            return false;
        }

        /// <summary>
        /// True when the next line starts like a continuation of the
        /// previous one (lower-case letter, closing bracket, punctuation).
        /// </summary>
        private static bool StartsLikeContinuation(string line)
        {
            if (line.Length == 0)
                return false;

            char c = line[0];
            if (c >= 'a' && c <= 'z')
                return true;
            if (c is ')' or ']' or '}' or ',' or ';' or ':' or '\'' or '"')
                return true;
            if (c >= '\u4E00' && c <= '\u9FFF')
                return true;
            if (c >= '\u3040' && c <= '\u30FF')
                return true;
            return false;
        }

        /// <summary>
        /// True when the previous line looks hard-wrapped: it is close to
        /// the column width and does not end with sentence punctuation.
        /// </summary>
        private static bool PreviousLooksWrapped(StringBuilder sb, int maxLineLength)
        {
            int end = sb.Length;
            while (end > 0 && sb[end - 1] == '\n')
                end--;

            // Find the start of the last line.
            int start = -1;
            for (int i = end - 1; i >= 0; i--)
            {
                if (sb[i] == '\n')
                {
                    start = i + 1;
                    break;
                }
            }
            if (start < 0)
                start = 0;

            int lineLength = end - start;
            return lineLength >= maxLineLength;
        }

        private static void AppendJoin(StringBuilder sb, string line)
        {
            // CJK does not use spaces between words.
            if (sb.Length > 0 && !char.IsWhiteSpace(sb[^1]))
            {
                char last = sb[^1];
                bool lastIsCjk = (last >= '\u4E00' && last <= '\u9FFF')
                                 || (last >= '\u3040' && last <= '\u30FF');
                bool firstIsCjk = line.Length > 0 && ((line[0] >= '\u4E00' && line[0] <= '\u9FFF')
                                 || (line[0] >= '\u3040' && line[0] <= '\u30FF'));
                if (!lastIsCjk || !firstIsCjk)
                    sb.Append(' ');
            }
            sb.Append(line);
        }
    }
}
