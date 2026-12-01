package com.livecaptions.translator.capture

/**
 * Buffers captured fragments and emits complete, translatable chunks.
 *
 * Ported from the Windows `CaptureAggregator.cs`. Screen text grows
 * character by character while the user types; without buffering the app
 * produced one translation per poll tick ("hONESTY IS THE" / "BEST POLICY
 * IN E" / ...) instead of one translation per sentence.
 */
class CaptureAggregator(
    maxChunkChars: Int = 600,
    idleFlushMs: Long = 1200,
    minChunkChars: Int = 2,
    private val now: () -> Long = { System.currentTimeMillis() }
) {
    private companion object {
        const val SENTENCE_TERMINATORS = "。！？!?…；;"
        const val ASCII_TERMINATOR = '.'
        const val MIN_MAX_CHUNK_CHARS = 32
        const val MIN_IDLE_FLUSH_MS = 100L
        const val MIN_CHUNK_CHARS = 1

        /**
         * Tokens that are routinely followed by a dot but never end a
         * sentence. Without this list "See Mr. Smith" was cut into
         * "See Mr." + "Smith", because the abbreviation looked like a
         * finished word.
         */
        val ABBREVIATIONS = setOf(
            "mr", "mrs", "ms", "dr", "prof", "sr", "jr", "st", "mt",
            "no", "vs", "etc", "al", "inc", "ltd", "co", "corp", "dept",
            "est", "fig", "vol", "approx", "cf", "eg", "ie", "am", "pm",
            "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "sept",
            "oct", "nov", "dec", "mon", "tue", "tues", "wed", "thu", "thur",
            "thurs", "fri", "sat", "sun", "univ", "assn", "bros", "gov",
            "capt", "sgt", "lt", "col", "gen", "sen", "rep", "pres",
            "e.g", "i.e", "u.s", "u.k"
        )
    }

    private val maxChunkChars: Int = maxOf(MIN_MAX_CHUNK_CHARS, maxChunkChars)
    private val idleFlushMs: Long = maxOf(MIN_IDLE_FLUSH_MS, idleFlushMs)
    private val minChunkChars: Int = maxOf(MIN_CHUNK_CHARS, minChunkChars)

    /**
     * The hard limit for the buffer.
     *
     * The buffer is normally drained one chunk at a time, but a single
     * huge fragment (a pasted document, a very long web page) would
     * otherwise be appended in one go and stay in memory until the
     * caller consumed it chunk by chunk. The buffer is therefore never
     * allowed to grow past this limit; the overflow is dropped.
     *
     * The limit is derived from the *clamped* chunk size. The explicit
     * "this." is required: inside an initializer the name would
     * otherwise resolve to the constructor parameter, which still holds
     * the unclamped value.
     */
    private val hardMaxChars: Int = this.maxChunkChars * 4

    private val pending = StringBuilder()
    private var lastAppendAt = 0L

    val pendingLength: Int get() = pending.length
    val isEmpty: Boolean get() = pending.isEmpty()

    /**
     * Appends newly observed text. Returns the chunk that should be
     * translated now, or null when more text is expected.
     */
    fun append(fragment: String?): String? {
        if (fragment.isNullOrBlank()) return flushIfIdle()

        // The buffer must never grow past the hard limit, not even for
        // a single huge fragment.
        val room = hardMaxChars - pending.length
        if (room <= 0) {
            pending.setLength(0)
        } else if (fragment.length > room) {
            pending.append(fragment, 0, room)
        } else {
            pending.append(fragment)
        }
        lastAppendAt = now()

        if (pending.length >= maxChunkChars) return takeChunk()

        val terminatorIndex = findTerminatorIndex()
        if (terminatorIndex >= 0) {
            val ready = pending.substring(0, terminatorIndex + 1).trim()
            pending.delete(0, terminatorIndex + 1)
            lastAppendAt = now()
            if (ready.length < minChunkChars) return null
            return ready
        }

        return null
    }

    /**
     * Call on every poll tick. Returns the buffered chunk when it has been
     * idle long enough (the user stopped typing), otherwise null.
     */
    fun flushIfIdle(): String? {
        if (pending.isEmpty()) return null
        if (lastAppendAt == 0L) return null
        if (now() - lastAppendAt < idleFlushMs) return null
        return takeChunk()
    }

    /** Discards the buffer without emitting anything. */
    fun reset() {
        pending.setLength(0)
        lastAppendAt = 0L
    }

    /**
     * Emits at most [maxChunkChars] characters.
     *
     * The buffer is NOT cleared completely: the remainder stays in the
     * buffer so that the next chunk continues the text. The previous
     * implementation emitted the whole buffer, so a single large
     * fragment (a pasted document, a huge web page) turned into one
     * gigantic translation request.
     */
    private fun takeChunk(): String? {
        if (pending.isEmpty()) return null

        val length = minOf(pending.length, maxChunkChars)
        val chunk = pending.substring(0, length).trim()
        pending.delete(0, length)
        lastAppendAt = now()

        if (chunk.length < minChunkChars) return null
        return chunk
    }

    /**
     * Index of the first sentence terminator in the buffer, or -1.
     *
     * An ASCII '.' only terminates a sentence when it is NOT part of a
     * decimal number ("3.14"), NOT an abbreviation ("Mr." / "e.g.") and
     * NOT the tail of an initialism ("U.S.").
     *
     * A '.' that is currently the last character is ambiguous ("3." vs
     * "Life.") and is deferred until more text arrives.
     */
    private fun findTerminatorIndex(): Int {
        for (i in pending.indices) {
            val c = pending[i]
            if (SENTENCE_TERMINATORS.contains(c)) return i
            if (c != ASCII_TERMINATOR) continue

            val digitBefore = i > 0 && pending[i - 1].isDigit()
            val digitAfter = i + 1 < pending.length && pending[i + 1].isDigit()

            // "3.14" -> the dot belongs to the number.
            if (digitBefore && digitAfter) continue

            // "Mr." / "e.g." / "U.S." -> an abbreviation is not a sentence end.
            if (isAbbreviation(i)) continue

            // "3." may still become "3.14" - wait until the next char is known.
            if (digitBefore) {
                if (i + 1 >= pending.length) return -1
                if (!pending[i + 1].isWhitespace()) continue
            }

            return i
        }
        return -1
    }

    /**
     * True when the dot at [index] belongs to an abbreviation or an
     * initialism instead of ending a sentence.
     */
    private fun isAbbreviation(index: Int): Boolean {
        // Collect the word that precedes the dot.
        var end = index
        while (end > 0 && (pending[end - 1].isLetter() || pending[end - 1] == '.')) end--
        if (end == index) return false

        val word = pending.substring(end, index)
        if (word.isEmpty()) return false

        // A single letter ("e." / "a.") is never a sentence end.
        if (word.length == 1) return true

        // "U.S." / "e.g." - an initialism, i.e. the word itself contains
        // a dot and every part is short.
        if (word.contains('.')) {
            val parts = word.split('.').filter { it.isNotEmpty() }
            if (parts.isNotEmpty() && parts.all { it.length <= 2 }) return true
        }

        return word.lowercase() in ABBREVIATIONS
    }
}
