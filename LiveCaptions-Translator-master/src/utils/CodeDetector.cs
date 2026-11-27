using System.Text.RegularExpressions;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Heuristic detector that separates source code from natural language.
    ///
    /// Design goal: never drop an ordinary sentence. The previous heuristic
    /// (still used verbatim on Android) matched bare keywords such as
    /// "return" / "static" / "public" anywhere in a line, which silently
    /// discarded perfectly translatable English sentences like
    /// "I will return to the office tomorrow.".
    ///
    /// The rules below are ordered from strong to weak evidence:
    ///   1. Strong code punctuation density (braces, semicolons, operators).
    ///   2. Statement-level code keywords (only at token boundaries).
    ///   3. Identifier-like tokens (camelCase, snake_case, dotted paths,
    ///      file extensions, URLs) - but only when they dominate the line.
    /// </summary>
    public static class CodeDetector
    {
        // Characters that strongly suggest source code.
        private const string CODE_SYMBOLS = "{}[];=<>|&/\\*+~^%#@";

        // Characters that are common in prose and therefore not evidence.
        private const string PROSE_SYMBOLS = "()";

        /// <summary>
        /// Keywords that only count as code when they appear as a standalone
        /// token (usually followed by a space or punctuation).
        /// </summary>
        private static readonly string[] CODE_KEYWORDS =
        [
            "function", "const", "var", "let", "def", "import", "export",
            "class", "return", "public", "private", "protected", "static",
            "void", "struct", "namespace", "package", "using", "include",
            "if", "for", "while", "switch", "catch", "throw", "new", "null",
            "undefined", "true", "false", "int", "float", "double", "bool",
            "async", "await", "elif", "except", "lambda", "pass", "end",
            "println", "printf", "console",
        ];

        // Keywords that are unambiguously code even inside a sentence.
        private static readonly string[] HARD_CODE_MARKERS =
        [
            "=>", "->", "::", "&&", "||", "==", "!=", "+=", "-=", "*=", "/=",
            "//", "/*", "*/", "#{", "${", "<?php", "</", "|>",
            "self.", "this.", "printf(", "print(",
        ];

        // File extensions that appear verbatim in code/paths.
        private static readonly string[] CODE_EXTENSIONS =
        [
            ".js", ".ts", ".tsx", ".jsx", ".json", ".py", ".cpp", ".cc", ".h",
            ".hpp", ".cs", ".java", ".kt", ".kts", ".go", ".rs", ".rb", ".php",
            ".html", ".htm", ".css", ".scss", ".sql", ".sh", ".bat", ".ps1",
            ".xml", ".yml", ".yaml", ".toml", ".gradle",
        ];

        private static readonly Regex CamelCaseToken =
            new(@"\b[A-Za-z][A-Za-z0-9]*[a-z][A-Z][A-Za-z0-9]*\b", RegexOptions.Compiled);

        private static readonly Regex SnakeCaseToken =
            new(@"\b[a-z][a-z0-9]*_[a-z0-9_]+\b", RegexOptions.Compiled);

        private static readonly Regex DottedPath =
            new(@"\b[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*){1,}\b", RegexOptions.Compiled);

        private static readonly Regex UrlLike =
            new(@"https?://|file://|[A-Za-z]:\\", RegexOptions.Compiled);

        /// <summary>
        /// Returns true when the line is very likely source code and should
        /// not be translated.
        /// </summary>
        public static bool IsCode(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return false;

            string trimmed = line.Trim();
            if (trimmed.Length < 4)
                return false;

            // 1. Hard markers anywhere -> code.
            foreach (string marker in HARD_CODE_MARKERS)
                if (trimmed.Contains(marker, StringComparison.Ordinal))
                    return true;

            // 2. Strong code punctuation density.
            int codeSymbols = 0;
            foreach (char c in trimmed)
            {
                if (CODE_SYMBOLS.Contains(c))
                    codeSymbols++;
            }
            if (codeSymbols >= 2 && codeSymbols / (double)trimmed.Length > 0.12)
                return true;

            // 3. Statement-level keywords at token boundaries.
            if (HasStatementKeyword(trimmed))
                return true;

            // 3b. Structural code patterns (assignment, method call,
            //     line-starter keywords).
            if (IsCodeByStructure(trimmed))
                return true;

            // 4. Identifier density heuristics.
            int identifierHits = 0;
            identifierHits += CamelCaseToken.Matches(trimmed).Count;
            identifierHits += SnakeCaseToken.Matches(trimmed).Count;
            identifierHits += DottedPath.Matches(trimmed).Count;
            if (identifierHits > 0)
            {
                // One identifier alone is not enough ("Google Drive" is prose).
                // Two or more, or one that covers most of the line, is code.
                //
                // The coverage threshold is deliberately generous: an
                // English sentence such as "Get started by uploading an
                // existing file" contains several capitalised words, and a
                // strict threshold discarded perfectly translatable prose.
                // A real code line is dominated by punctuation and has
                // hardly any spaces, so the space ratio is the reliable
                // signal instead.
                int longest = LongestIdentifierLength(trimmed);
                double spaceRatio = trimmed.Count(c => c == ' ') / (double)trimmed.Length;

                bool looksLikeProse = spaceRatio > 0.10 && trimmed.Length > 40;

                if (!looksLikeProse &&
                    (identifierHits >= 2 || longest >= Math.Max(12, trimmed.Length * 0.6)))
                    return true;
            }

            // 5. File extension.
            foreach (string ext in CODE_EXTENSIONS)
                if (trimmed.Contains(ext, StringComparison.OrdinalIgnoreCase))
                    return true;

            // 6. URL / filesystem path.
            if (UrlLike.IsMatch(trimmed))
                return true;

            // 7. A single long token with no spaces (identifier / hash / path).
            //    CJK text is excluded on purpose: Chinese and Japanese
            //    sentences never contain spaces, so this rule would
            //    otherwise reject every normal CJK sentence.
            if (!trimmed.Contains(' ') && trimmed.Length > 18 && !ContainsCjk(trimmed))
                return true;

            return false;
        }

        /// <summary>
        /// True when the text contains a CJK character. CJK prose is
        /// written without spaces, so the space-based heuristics have to
        /// treat it differently.
        /// </summary>
        private static bool ContainsCjk(string text)
        {
            foreach (char c in text)
            {
                if ((c >= '\u4E00' && c <= '\u9FFF') ||   // Unified Ideographs
                    (c >= '\u3400' && c <= '\u4DBF') ||   // Extension A
                    (c >= '\u3040' && c <= '\u30FF') ||   // Hiragana / Katakana
                    (c >= '\uAC00' && c <= '\uD7AF'))      // Hangul
                    return true;
            }
            return false;
        }

        /// <summary>
        /// True when the line contains a code keyword used in a statement
        /// position (i.e. followed by an identifier, "(" or "=").
        /// </summary>
        private static bool HasStatementKeyword(string trimmed)
        {
            foreach (string keyword in CODE_KEYWORDS)
            {
                int index = trimmed.IndexOf(keyword, StringComparison.Ordinal);
                while (index >= 0)
                {
                    if (IsTokenBoundary(trimmed, index, keyword.Length) &&
                        HasCodeNeighbour(trimmed, index, keyword.Length))
                        return true;
                    index = trimmed.IndexOf(keyword, index + 1, StringComparison.Ordinal);
                }
            }
            return false;
        }

        private static bool IsTokenBoundary(string text, int start, int length)
        {
            if (start > 0)
            {
                char before = text[start - 1];
                if (char.IsLetterOrDigit(before) || before == '_')
                    return false;
            }
            int end = start + length;
            if (end < text.Length)
            {
                char after = text[end];
                if (char.IsLetterOrDigit(after) || after == '_')
                    return false;
            }
            return true;
        }

        /// <summary>
        /// A keyword is "code" when the token right after it looks like code
        /// (an identifier, "(" or "="). "I will return to" -> "to" is a word,
        /// so it is not code; "public static void Main" -> "static void" is.
        /// </summary>
        private static bool HasCodeNeighbour(string text, int start, int length)
        {
            int end = start + length;
            int i = end;
            while (i < text.Length && text[i] == ' ')
                i++;
            if (i >= text.Length)
                return false;

            char next = text[i];
            if (next == '(' || next == '=' || next == '[')
                return true;

            // Identifier-ish token: camelCase, snake_case or a name containing
            // an upper-case letter. A plain lowercase English word is prose.
            int wordStart = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                i++;
            string word = text[wordStart..i];
            if (word.Length == 0)
                return false;

            if (word.Contains('_'))
                return true;
            if (word.Any(char.IsUpper))
                return true;

            return false;
        }

        /// <summary>
        /// Keywords that are *only* ever used as statement starters in code
        /// and never as ordinary English words in the middle of a sentence.
        /// When one of these appears at the beginning of a line, the line is
        /// code regardless of what follows ("import os", "def main():",
        /// "function add(a, b) { ... }").
        /// </summary>
        private static readonly string[] LINE_STARTER_KEYWORDS =
        [
            "import", "export", "def", "function", "class", "struct",
            "namespace", "package", "using", "include", "const", "let", "var",
            "public", "private", "protected", "static", "void", "async",
            "await", "elif", "except", "lambda",
        ];

        /// <summary>
        /// Assignment / call patterns that only occur in code:
        ///   "x = value", "value := compute(...)", "obj.method(arg)".
        /// </summary>
        private static readonly Regex AssignmentOrCall =
            new(@"\b[A-Za-z_][A-Za-z0-9_]*\s*(:=|=)\s*[A-Za-z_(]",
                RegexOptions.Compiled);

        private static readonly Regex MethodCall =
            new(@"\b[A-Za-z_][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_]*\s*\(",
                RegexOptions.Compiled);

        private static bool IsCodeByStructure(string trimmed)
        {
            // "x = value" / "value := compute(x)"
            if (AssignmentOrCall.IsMatch(trimmed))
                return true;

            // "obj.method("
            if (MethodCall.IsMatch(trimmed))
                return true;

            // Line starts with an unambiguous statement keyword.
            string firstWord = FirstWord(trimmed);
            if (firstWord.Length > 0 &&
                LINE_STARTER_KEYWORDS.Contains(firstWord, StringComparer.Ordinal))
                return true;

            return false;
        }

        private static string FirstWord(string text)
        {
            int i = 0;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                i++;
            return text[..i];
        }

        private static int LongestIdentifierLength(string text)
        {
            int longest = 0;
            foreach (Match m in CamelCaseToken.Matches(text))
                longest = Math.Max(longest, m.Length);
            foreach (Match m in SnakeCaseToken.Matches(text))
                longest = Math.Max(longest, m.Length);
            foreach (Match m in DottedPath.Matches(text))
                longest = Math.Max(longest, m.Length);
            return longest;
        }
    }
}
