package com.livecaptions.translator.translate

/**
 * Text normalisation shared by every capture path.
 *
 * Ported from the Windows `TextSanitizer.cs` so both platforms behave
 * identically. The most valuable trick comes from CopyTranslator: text
 * copied out of a PDF or a narrow web column arrives with a hard line
 * break in the middle of every sentence. Feeding that straight to a
 * translator produces garbage, because the line break is read as a
 * sentence boundary.
 */
object TextSanitizer {

    private val TRAILING_WS = Regex("[ \\t　]+$")
    private val LEADING_WS = Regex("^[ \\t　]+")
    private val BLANK_LINES = Regex("\n{3,}")
    private val BULLET = Regex("^\\d+[.)]\\s")

    /**
     * Removes the artefacts that make copied text hard to translate.
     *
     * @param text raw text, typically from the clipboard or the screen
     * @param maxLineLength lines longer than this are treated as
     *        hard-wrapped and joined (PDF columns are 60-80 chars wide)
     */
    fun sanitize(text: String?, maxLineLength: Int = 80): String {
        if (text.isNullOrBlank()) return ""

        var normalized = text.replace("\r\n", "\n").replace('\r', '\n')
        normalized = BLANK_LINES.replace(normalized, "\n\n")

        val lines = normalized.split('\n')
        val sb = StringBuilder()
        var inCodeBlock = false

        for (raw in lines) {
            val line = LEADING_WS.replace(raw, "").trimEnd()
            val trimmed = line.trim()

            // Keep fenced code blocks verbatim - joining their lines
            // would destroy the code.
            if (trimmed.startsWith("```")) {
                inCodeBlock = !inCodeBlock
                sb.append(line).append('\n')
                continue
            }
            if (inCodeBlock) {
                sb.append(line).append('\n')
                continue
            }

            if (trimmed.isEmpty()) {
                if (sb.isNotEmpty() && !sb.endsWith("\n")) sb.append('\n')
                continue
            }

            val isHeading = trimmed.startsWith("#")
            val isBullet = trimmed.startsWith("-") || trimmed.startsWith("*") ||
                BULLET.containsMatchIn(trimmed)
            val isTableRow = trimmed.count { it == '|' } >= 2

            if (sb.isNotEmpty() && !sb.endsWith("\n") && !isHeading && !isBullet && !isTableRow) {
                if (endsWithSentencePunctuation(sb)) {
                    // The previous line was a complete sentence; start a
                    // new paragraph rather than gluing them together.
                    sb.append('\n')
                } else if (startsLikeContinuation(trimmed) || previousLooksWrapped(sb, maxLineLength)) {
                    appendJoin(sb, trimmed)
                } else {
                    sb.append('\n')
                }
            }

            sb.append(line).append('\n')
        }

        var result = sb.toString().trim('\n')

        // Re-join the lines that were merged into paragraphs.
        result = result.replace(Regex("\n(?=[a-z])"), " ")
        result = result.replace(Regex("\n(?=[一-鿿])"), "")

        return result.trim()
    }

    private fun endsWithSentencePunctuation(sb: StringBuilder): Boolean {
        var i = sb.length - 1
        var steps = 0
        while (i >= 0 && steps < 3) {
            val c = sb[i]
            if (c.isWhitespace()) {
                i--
                steps++
                continue
            }
            return c in ".!?。！？…;；"
        }
        return false
    }

    /** True when the next line starts like a continuation of the previous. */
    private fun startsLikeContinuation(line: String): Boolean {
        if (line.isEmpty()) return false
        val c = line[0]
        return c in 'a'..'z' ||
            c in ')'..')' || c == ')' || c == ']' || c == '}' ||
            c == ',' || c == ';' || c == ':' || c == '\'' || c == '"' ||
            c in '一'..'鿿' || c in '぀'..'ヿ'
    }

    /** True when the previous line looks hard-wrapped by the layout. */
    private fun previousLooksWrapped(sb: StringBuilder, maxLineLength: Int): Boolean {
        var end = sb.length
        while (end > 0 && sb[end - 1] == '\n') end--
        var start = sb.lastIndexOf("\n", maxOf(0, end - 1))
        if (start < 0) start = 0 else start++
        return (end - start) >= maxLineLength
    }

    private fun appendJoin(sb: StringBuilder, line: String) {
        if (sb.isNotEmpty() && !sb.last().isWhitespace()) {
            val last = sb.last()
            val lastIsCjk = last in '一'..'鿿' || last in '぀'..'ヿ'
            val firstIsCjk = line.isNotEmpty() &&
                (line[0] in '一'..'鿿' || line[0] in '぀'..'ヿ')
            if (!lastIsCjk || !firstIsCjk) sb.append(' ')
        }
        sb.append(line)
    }

    private fun StringBuilder.endsWith(suffix: String): Boolean =
        this.length >= suffix.length && this.substring(this.length - suffix.length) == suffix
}
