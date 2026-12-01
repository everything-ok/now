package com.livecaptions.translator.translate

/**
 * Heuristic code detector: captured screen text often includes editor or
 * terminal fragments; translating code is noise, so skip it.
 *
 * Ported from the Windows `CodeDetector.cs` so both platforms behave
 * identically. The previous version matched bare keywords ("return",
 * "static", "public") anywhere in a line, which silently discarded
 * perfectly translatable sentences such as
 * "I will return to the office tomorrow.".
 */
object CodeFilter {

    private val CODE_SYMBOLS = "{}[];=<>|&/\\*+~^%#@".toSet()

    private val HARD_CODE_MARKERS = listOf(
        "=>", "->", "::", "&&", "||", "==", "!=", "+=", "-=", "*=", "/=",
        "//", "/*", "*/", "#{", "\${", "<?php", "</", "|>",
        "self.", "this.", "printf(", "print("
    )

    private val CODE_KEYWORDS = listOf(
        "function", "const", "var", "let", "def", "import", "export",
        "class", "return", "public", "private", "protected", "static",
        "void", "struct", "namespace", "package", "using", "include",
        "if", "for", "while", "switch", "catch", "throw", "new", "null",
        "undefined", "true", "false", "int", "float", "double", "bool",
        "async", "await", "elif", "except", "lambda", "pass", "end",
        "println", "printf", "console"
    )

    private val CODE_EXTENSIONS = listOf(
        ".js", ".ts", ".tsx", ".jsx", ".json", ".py", ".cpp", ".cc", ".h",
        ".hpp", ".cs", ".java", ".kt", ".kts", ".go", ".rs", ".rb", ".php",
        ".html", ".htm", ".css", ".scss", ".sql", ".sh", ".bat", ".ps1",
        ".xml", ".yml", ".yaml", ".toml", ".gradle"
    )

    private val CAMEL_CASE = Regex("""\b[A-Za-z][A-Za-z0-9]*[a-z][A-Z][A-Za-z0-9]*\b""")
    private val SNAKE_CASE = Regex("""\b[a-z][a-z0-9]*_[a-z0-9_]+\b""")
    private val DOTTED_PATH = Regex("""\b[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*){1,}\b""")
    private val URL_LIKE = Regex("""https?://|file://|[A-Za-z]:\\""")

    /**
     * Keywords that are only ever used as statement starters in code and
     * never as ordinary English words in the middle of a sentence.
     * When one of these starts a line, the line is code regardless of
     * what follows ("import os", "def main():", "function add(a, b) {").
     */
    private val LINE_STARTER_KEYWORDS = setOf(
        "import", "export", "def", "function", "class", "struct",
        "namespace", "package", "using", "include", "const", "let", "var",
        "public", "private", "protected", "static", "void", "async",
        "await", "elif", "except", "lambda"
    )

    /** "x = value" / "value := compute(...)". */
    private val ASSIGNMENT_OR_CALL =
        Regex("""\b[A-Za-z_][A-Za-z0-9_]*\s*(:=|=)\s*[A-Za-z_(]""")

    /** "obj.method(" */
    private val METHOD_CALL =
        Regex("""\b[A-Za-z_][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_]*\s*\(""")

    fun isCode(line: String?): Boolean {
        if (line.isNullOrBlank()) return false

        val trimmed = line.trim()
        if (trimmed.length < 4) return false

        // 1. Hard markers anywhere -> code.
        for (marker in HARD_CODE_MARKERS) {
            if (trimmed.contains(marker)) return true
        }

        // 2. Strong code punctuation density.
        var codeSymbols = 0
        for (c in trimmed) if (c in CODE_SYMBOLS) codeSymbols++
        if (codeSymbols >= 2 && codeSymbols.toDouble() / trimmed.length > 0.12) return true

        // 3. Statement-level keywords at token boundaries.
        if (hasStatementKeyword(trimmed)) return true

        // 4. Structural patterns (assignment, method call, line starter).
        if (isCodeByStructure(trimmed)) return true

        // 5. Identifier density heuristics.
        val camel = CAMEL_CASE.findAll(trimmed).toList()
        val snake = SNAKE_CASE.findAll(trimmed).toList()
        val dotted = DOTTED_PATH.findAll(trimmed).toList()
        val identifierHits = camel.size + snake.size + dotted.size
        if (identifierHits > 0) {
            val longest = (camel + snake + dotted).maxOfOrNull { it.value.length } ?: 0

            // A real code line is dominated by punctuation and has hardly
            // any spaces, so the space ratio is the reliable signal. An
            // English sentence such as "Get started by uploading an
            // existing file" contains several capitalised words, and a
            // strict threshold discarded perfectly translatable prose.
            val spaceRatio = trimmed.count { it == ' ' }.toDouble() / trimmed.length
            val looksLikeProse = spaceRatio > 0.10 && trimmed.length > 40

            if (!looksLikeProse &&
                (identifierHits >= 2 || longest >= maxOf(12, (trimmed.length * 0.6).toInt()))
            ) return true
        }

        // 6. File extension.
        for (ext in CODE_EXTENSIONS) {
            if (trimmed.contains(ext, ignoreCase = true)) return true
        }

        // 7. URL / filesystem path.
        if (URL_LIKE.containsMatchIn(trimmed)) return true

        // 8. A single long token with no spaces (identifier / hash / path).
        //    CJK text is excluded on purpose: Chinese and Japanese
        //    sentences never contain spaces, so this rule would
        //    otherwise reject every normal CJK sentence.
        if (!trimmed.contains(' ') && trimmed.length > 18 && !containsCjk(trimmed)) return true

        return false
    }

    /**
     * True when the line shows a code structure that prose never has:
     * an assignment, a method call or a statement keyword at the start.
     */
    private fun isCodeByStructure(trimmed: String): Boolean {
        if (ASSIGNMENT_OR_CALL.containsMatchIn(trimmed)) return true
        if (METHOD_CALL.containsMatchIn(trimmed)) return true

        val firstWord = firstWord(trimmed)
        if (firstWord.isNotEmpty() && firstWord in LINE_STARTER_KEYWORDS) return true

        return false
    }

    private fun firstWord(text: String): String {
        var i = 0
        while (i < text.length && (text[i].isLetterOrDigit() || text[i] == '_')) i++
        return text.substring(0, i)
    }

    /**
     * True when the text contains a CJK character. CJK prose is written
     * without spaces, so the space-based heuristics have to treat it
     * differently.
     */
    private fun containsCjk(text: String): Boolean {
        for (c in text) {
            if (c.code in 0x4E00..0x9FFF ||   // Unified Ideographs
                c.code in 0x3400..0x4DBF ||   // Extension A
                c.code in 0x3040..0x30FF ||   // Hiragana / Katakana
                c.code in 0xAC00..0xD7AF      // Hangul
            ) return true
        }
        return false
    }

    private fun hasStatementKeyword(text: String): Boolean {
        for (keyword in CODE_KEYWORDS) {
            var index = text.indexOf(keyword)
            while (index >= 0) {
                if (isTokenBoundary(text, index, keyword.length) &&
                    hasCodeNeighbour(text, index, keyword.length)
                ) return true
                index = text.indexOf(keyword, index + 1)
            }
        }
        return false
    }

    private fun isTokenBoundary(text: String, start: Int, length: Int): Boolean {
        if (start > 0) {
            val before = text[start - 1]
            if (before.isLetterOrDigit() || before == '_') return false
        }
        val end = start + length
        if (end < text.length) {
            val after = text[end]
            if (after.isLetterOrDigit() || after == '_') return false
        }
        return true
    }

    /**
     * A keyword is "code" when the token right after it looks like code
     * (an identifier, "(" or "="). "I will return to" -> "to" is a plain
     * word so it is prose; "public static void Main" -> "static void" is code.
     */
    private fun hasCodeNeighbour(text: String, start: Int, length: Int): Boolean {
        var i = start + length
        while (i < text.length && text[i] == ' ') i++
        if (i >= text.length) return false

        val next = text[i]
        if (next == '(' || next == '=' || next == '[') return true

        val wordStart = i
        while (i < text.length && (text[i].isLetterOrDigit() || text[i] == '_')) i++
        val word = text.substring(wordStart, i)
        if (word.isEmpty()) return false

        if (word.contains('_')) return true
        if (word.any { it.isUpperCase() }) return true

        return false
    }
}
