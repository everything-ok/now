package com.livecaptions.translator.asr

/**
 * Decides when an in-progress speech hypothesis should be translated.
 *
 * The recognizer reports a new hypothesis several times per second.
 * Translating every one of them would flood the translation engine with
 * requests for text that is still being changed, and the screen would
 * flicker between half-finished sentences.
 *
 * The gate applies three rules:
 *
 *  1. a minimum interval between two translations, so the recognizer has
 *     to change noticeably before another request is made,
 *  2. the hypothesis must have grown, so a correction of the tail does
 *     not trigger a new request,
 *  3. only the newest hypothesis is kept: a hypothesis that arrives while
 *     another one is still being translated replaces it.
 *
 * This mirrors the Windows `PartialTranslationGate`, so that the two
 * platforms behave the same way.
 */
class PartialTranslationGate(
    /** The minimum time between two accepted hypotheses, in milliseconds. */
    var minimumIntervalMs: Long = 700L
) {

    private val lock = Any()

    private var pendingText: String = ""
    private var pending: Boolean = false
    private var takenText: String = ""
    private var lastAcceptedLength: Int = 0
    private var lastAcceptedTick: Long = 0

    /** The number of hypotheses that were accepted. */
    var acceptedCount: Int = 0
        private set

    /** The number of hypotheses that were rejected. */
    var rejectedCount: Int = 0
        private set

    /**
     * Offers a new hypothesis to the gate.
     *
     * @param text the hypothesis reported by the recognizer
     * @param nowTick the current time in milliseconds; passed in so the
     *   gate can be tested without waiting
     * @return true when the hypothesis was accepted and should be translated
     */
    fun offer(text: String?, nowTick: Long): Boolean {
        if (text.isNullOrBlank()) return false
        val trimmed = text.trim()

        synchronized(lock) {
            // The hypothesis has to grow. A recognizer that revises the
            // tail of a sentence produces a text that is not longer than
            // the previous one, and translating it again would only cost
            // a request.
            if (trimmed.length < lastAcceptedLength) {
                rejectedCount++
                return false
            }

            if (nowTick - lastAcceptedTick < minimumIntervalMs) {
                rejectedCount++
                return false
            }

            lastAcceptedLength = trimmed.length
            lastAcceptedTick = nowTick
            acceptedCount++

            // Only the newest hypothesis is kept.
            pendingText = trimmed
            pending = true
            return true
        }
    }

    /**
     * Takes the hypothesis that is waiting to be translated.
     *
     * @return the hypothesis, or an empty string when nothing is waiting
     */
    fun take(): String = synchronized(lock) {
        if (!pending) return ""
        pending = false
        val text = pendingText
        pendingText = ""

        // The hypothesis that was sent is remembered: a newer one may
        // arrive while the translation is running, and the translation of
        // the old one must then be dropped.
        takenText = text
        text
    }

    /** True when a hypothesis is waiting to be translated. */
    val hasPending: Boolean
        get() = synchronized(lock) { pending }

    /**
     * True when the given text is still the one that was sent last.
     *
     * The translation loop uses this to discard a translation whose
     * hypothesis was already replaced while the request was running.
     */
    fun isCurrent(text: String?): Boolean = synchronized(lock) {
        if (pending) return false
        takenText == text
    }

    /**
     * Throws away the pending hypothesis and forgets the growth rule.
     *
     * It is called when the recognizer reaches an endpoint: the final
     * sentence takes over, and the next utterance starts from scratch.
     */
    fun reset() = synchronized(lock) {
        pending = false
        pendingText = ""
        takenText = ""
        lastAcceptedLength = 0
        lastAcceptedTick = 0
    }
}
