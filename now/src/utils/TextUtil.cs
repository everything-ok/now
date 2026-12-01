using System.Text;

namespace LiveCaptionsTranslator.utils
{
    public static class TextUtil
    {
        public static readonly char[] PUNC_EOS = ".?!。？！".ToCharArray();
        public static readonly char[] PUNC_COMMA = ",，、—\n".ToCharArray();

        public const int SHORT_THRESHOLD = 10;
        public const int MEDIUM_THRESHOLD = 40;
        public const int LONG_THRESHOLD = 160;
        public const int VERYLONG_THRESHOLD = 220;

        public const double SIM_THRESHOLD = 0.6;

        public static string ShortenDisplaySentence(string text, int maxByteLength)
        {
            while (Encoding.UTF8.GetByteCount(text) >= maxByteLength)
            {
                int puncIndex = text.IndexOfAny(PUNC_EOS.Concat(PUNC_COMMA).ToArray());
                if (puncIndex < 0 || puncIndex + 1 >= text.Length)
                    break;
                text = text.Substring(puncIndex + 1);
            }
            return text;
        }

        public static string ReplaceNewlines(string text, int byteThreshold)
        {
            string[] splits = text.Split('\n');
            for (int i = 0; i < splits.Length; i++)
            {
                splits[i] = splits[i].Trim();

                // An empty segment (e.g. from two consecutive line breaks)
                // has no last character to look at.
                if (splits[i].Length == 0)
                {
                    if (i == splits.Length - 1)
                        continue;
                    splits[i] = " ";
                    continue;
                }

                if (i == splits.Length - 1)
                    continue;

                char lastChar = splits[i][^1];
                if (Encoding.UTF8.GetByteCount(splits[i]) >= byteThreshold)
                    splits[i] += isCJChar(lastChar) ? "。" : ". ";
                else
                    splits[i] += isCJChar(lastChar) ? "——" : "—";
            }
            return string.Join("", splits);
        }

        public static bool isCJChar(char ch)
        {
            return
                (ch >= '\u4E00' && ch <= '\u9FFF') ||   // CJ Unified Ideographs
                (ch >= '\u3400' && ch <= '\u4DBF') ||   // CJ Unified Ideographs Extension A
                (ch >= '\u3000' && ch <= '\u303F') ||   // CJ Symbols and Punctuation
                (ch >= '\u3040' && ch <= '\u309F') ||   // Hiragana
                (ch >= '\u30A0' && ch <= '\u30FF') ||   // Katakana
                (ch >= '\u31F0' && ch <= '\u31FF') ||   // Katakana Phonetic Extensions
                (ch >= '\u3200' && ch <= '\u32FF') ||   // Enclosed CJ Letters and Months
                (ch >= '\u3300' && ch <= '\u33FF');     // CJ Unit Symbols
        }

        /// <summary>
        /// True when a recognised fragment carries no meaningful content.
        ///
        /// A live recognizer constantly emits fragments like "M." or
        /// "N." - single letters it picked from breaths, clicks and
        /// background sounds. Translating them floods the caption, the
        /// history and above all the spoken channel with garbage that
        /// interrupts every real sentence, so they are dropped before
        /// they enter the pipeline.
        ///
        /// The rule is deliberately narrow: punctuation-only text and a
        /// lone latin letter or digit are noise; everything else -
        /// including genuinely short answers like "\u597D\u3002" or "OK" - is
        /// kept, because cutting real speech would be worse than the
        /// noise.
        /// </summary>
        public static bool IsNoiseFragment(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return true;

            int cjkChars = 0;
            int latinLetters = 0;
            int digits = 0;

            foreach (char c in text)
            {
                if (char.IsAsciiLetter(c))
                    latinLetters++;
                else if (char.IsDigit(c))
                    digits++;
                else if (c > 0x2E80 && !char.IsPunctuation(c) && !char.IsWhiteSpace(c) && !char.IsSymbol(c))
                    cjkChars++;
            }

            if (cjkChars + latinLetters + digits == 0)
                return true;   // punctuation and symbols only

            // "M.", "N.", "x" - a single latin letter or a single digit
            // is a recognised click or breath, not a word.
            if (cjkChars == 0 && latinLetters + digits <= 1)
                return true;

            // A single CJK character ("\u597d\u3002") is kept: it is a plausible
            // real answer, and cutting real speech would be worse than
            // the noise it might be.

            return false;
        }

        public static double Similarity(string text1, string text2)
        {
            if (text1.StartsWith(text2) || text2.StartsWith(text1))
                return 1.0;
            int distance = LevenshteinDistance(text1, text2);
            int maxLen = Math.Max(text1.Length, text2.Length);
            return (maxLen == 0) ? 1.0 : (1.0 - (double)distance / maxLen);
        }

        public static int LevenshteinDistance(string text1, string text2)
        {
            if (string.IsNullOrEmpty(text1))
                return string.IsNullOrEmpty(text2) ? 0 : text2.Length;
            if (string.IsNullOrEmpty(text2))
                return text1.Length;

            if (text1.Length > text2.Length)
                (text2, text1) = (text1, text2);

            int len1 = text1.Length;
            int len2 = text2.Length;

            int[] previous = new int[len1 + 1];
            int[] current = new int[len1 + 1];

            for (int i = 0; i <= len1; i++)
                previous[i] = i;
            for (int j = 1; j <= len2; j++)
            {
                current[0] = j;
                for (int i = 1; i <= len1; i++)
                {
                    int cost = (text1[i - 1] == text2[j - 1]) ? 0 : 1;
                    current[i] = Math.Min(
                        Math.Min(current[i - 1] + 1, previous[i] + 1),
                        previous[i - 1] + cost);
                }
                (current, previous) = (previous, current);
            }

            return previous[len1];
        }

        /// <summary>
        /// Removes the redundant slashes of a URL and the trailing slash.
        ///
        /// Only the path is cleaned: the "//" behind the scheme belongs
        /// to the scheme ("file:///C:/x" must not become "file:/C:/x"),
        /// and the "//" of a host is meaningful too.
        /// </summary>
        public static string NormalizeUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
                return url;

            var protocolMatch = RegexPatterns.UrlScheme().Match(url);
            string protocol = protocolMatch.Success ? protocolMatch.Value : "";

            string rest = url.Substring(protocol.Length);

            // The part after the scheme can be "host/path" or, for a
            // scheme without an authority, just a path. The authority
            // is kept as it is, so that "http://host//a" becomes
            // "http://host/a" and not "http:/host/a".
            string authority = string.Empty;
            string path = rest;
            if (rest.StartsWith("//", StringComparison.Ordinal))
            {
                int pathStart = rest.IndexOf('/', 2);
                if (pathStart < 0)
                {
                    authority = rest;
                    path = string.Empty;
                }
                else
                {
                    authority = rest[..pathStart];
                    path = rest[pathStart..];
                }
            }

            path = RegexPatterns.MultipleSlashes().Replace(path, "/");
            path = path.TrimEnd('/');

            return protocol + authority + path;
        }
    }
}
