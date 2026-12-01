package com.livecaptions.translator.asr

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Tests of the gate that decides when an in-progress speech hypothesis
 * should be translated.
 *
 * These mirror the Windows `PartialTranslationGateTests`, so that the two
 * platforms behave the same way.
 */
class PartialTranslationGateTest {

    @Test
    fun `the first hypothesis is accepted`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 0)
        assertTrue(gate.offer("hello", 1000))
        assertEquals("hello", gate.take())
    }

    @Test
    fun `an empty hypothesis is rejected`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 0)
        assertFalse(gate.offer("", 1000))
        assertFalse(gate.offer("   ", 1000))
        assertFalse(gate.offer(null, 1000))
        assertEquals("", gate.take())
    }

    @Test
    fun `a hypothesis within the minimum interval is rejected`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 700)
        assertTrue(gate.offer("hello", 1000))
        assertEquals("hello", gate.take())

        // 100 ms later: too soon for another request.
        assertFalse(gate.offer("hello world", 1100))
        assertEquals("", gate.take())
    }

    @Test
    fun `a hypothesis after the minimum interval is accepted`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 700)
        assertTrue(gate.offer("hello", 1000))
        assertEquals("hello", gate.take())

        assertTrue(gate.offer("hello world", 1800))
        assertEquals("hello world", gate.take())
    }

    @Test
    fun `a shorter hypothesis is rejected`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 0)
        assertTrue(gate.offer("hello world", 1000))
        assertEquals("hello world", gate.take())

        // The recognizer revised the tail of the sentence.
        assertFalse(gate.offer("hello", 2000))
        assertEquals("", gate.take())
    }

    @Test
    fun `a newer hypothesis replaces the pending one`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 0)
        assertTrue(gate.offer("hel", 1000))
        assertTrue(gate.offer("hello", 2000))

        // Only the newest hypothesis is translated.
        assertEquals("hello", gate.take())
    }

    @Test
    fun `take empties the pending hypothesis`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 0)
        gate.offer("hello", 1000)
        assertEquals("hello", gate.take())
        assertEquals("", gate.take())
        assertFalse(gate.hasPending)
    }

    @Test
    fun `isCurrent is false while a newer hypothesis is waiting`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 0)
        gate.offer("hello", 1000)
        val text = gate.take()

        // Nothing newer arrived.
        assertTrue(gate.isCurrent(text))

        // A newer hypothesis arrived while the request was running.
        gate.offer("hello world", 2000)
        assertFalse(gate.isCurrent(text))
    }

    @Test
    fun `reset discards the pending hypothesis`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 0)
        gate.offer("hello", 1000)
        gate.reset()
        assertEquals("", gate.take())
        assertFalse(gate.hasPending)
    }

    @Test
    fun `reset allows a shorter hypothesis again`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 0)
        gate.offer("hello world", 1000)
        gate.take()

        // The gate is reset at the endpoint of an utterance.
        gate.reset()

        // The next utterance starts from scratch.
        assertTrue(gate.offer("hi", 2000))
        assertEquals("hi", gate.take())
    }

    @Test
    fun `the counters report what was accepted and rejected`() {
        val gate = PartialTranslationGate(minimumIntervalMs = 700)
        gate.offer("hello", 1000)
        gate.offer("hello world", 1100)
        gate.offer("hi", 5000)

        assertEquals(1, gate.acceptedCount)
        assertEquals(2, gate.rejectedCount)
    }
}
