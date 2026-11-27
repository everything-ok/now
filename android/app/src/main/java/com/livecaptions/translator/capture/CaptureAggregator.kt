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
    private val maxChunkChars: Int = 600,
    private val idleFlushMs: Long = 1200,
    private val minChunkChars: Int = 2,
    private val now: () -> Long = { System.currentTimeMillis() }
) {
    private companion object {
        const val SENTENCE_TERMINATORS = "。！？!?…；;"
        const val ASCII_TERMINATOR = '.'
    }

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

        pending.append(fragment)
        lastAppendAt = now()

        if (pending.length >= maxChunkChars) return takeAll()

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
        return takeAll()
    }

    /** Discards the buffer without emitting anything. */
    fun reset() {
        pending.setLength(0)
        lastAppendAt = 0L
    }

    private fun takeAll(): String? {
        if (pending.isEmpty()) return null
        val chunk = pending.toString().trim()
        pending.setLength(0)
        lastAppendAt = 0L
        if (chunk.length < minChunkChars) return null
        return chunk
    }

    /**
     * Index of the first sentence terminator in the buffer, or -1.
     *
     * An ASCII '.' only terminates a sentence when it is NOT part of a
     * decimal number ("3.14") and NOT an abbreviation marker. A '.' that
     * is currently the last character is ambiguous ("3." vs "Life.") and is
     * deferred until more text arrives.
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

            // "Mr." / "e.g." -> a single letter before the dot is an abbreviation.
            if (i > 0 && pending[i - 1].isLetter()) {
                var run = 0
                var j = i - 1
                while (j >= 0 && pending[j].isLetter()) {
                    run++
                    j--
                }
                if (run == 1) continue
            }

            // "3." may still become "3.14" - wait until the next char is known.
            if (digitBefore) {
                if (i + 1 >= pending.length) return -1
                if (!pending[i + 1].isWhitespace()) continue
            }

            return i
        }
        return -1
    }
}
