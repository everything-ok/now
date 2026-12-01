package com.livecaptions.translator.capture

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Tests of the sentence aggregator.
 *
 * The aggregator buffers the fragments that the capture produces and
 * emits one complete chunk per sentence. The clock is injected, so the
 * tests are deterministic.
 */
class CaptureAggregatorTest {

    @Test
    fun `a fragment without a terminator is buffered`() {
        val aggregator = CaptureAggregator()

        assertNull(aggregator.append("Water freezes at zero degrees"))

        // The text must stay in the buffer - it is not translated yet.
        assertEquals("Water freezes at zero degrees".length, aggregator.pendingLength)
    }

    @Test
    fun `a complete sentence is emitted`() {
        val aggregator = CaptureAggregator()

        assertNull(aggregator.append("Water freezes at zero degrees"))
        val ready = aggregator.append(" Celsius.")

        assertEquals("Water freezes at zero degrees Celsius.", ready)
    }

    @Test
    fun `only the first sentence of a fragment is emitted`() {
        val aggregator = CaptureAggregator()

        val ready = aggregator.append("First one. Second one. Third one.")

        // The tail must not be swallowed.
        assertEquals("First one.", ready)
    }

    @Test
    fun `a decimal number is not a sentence end`() {
        val aggregator = CaptureAggregator()

        assertNull(aggregator.append("The value is 3.14 exactly"))

        val ready = aggregator.append(" today.")

        assertEquals("The value is 3.14 exactly today.", ready)
    }

    @Test
    fun `an abbreviation is not a sentence end`() {
        val aggregator = CaptureAggregator()

        assertNull(aggregator.append("See Mr. Smith"))

        val ready = aggregator.append(" tomorrow.")

        assertEquals("See Mr. Smith tomorrow.", ready)
    }

    @Test
    fun `an initialism is not a sentence end`() {
        val aggregator = CaptureAggregator()

        assertNull(aggregator.append("The U.S. team"))

        val ready = aggregator.append(" arrived.")

        assertEquals("The U.S. team arrived.", ready)
    }

    @Test
    fun `a normal word ending in a dot ends the sentence`() {
        val aggregator = CaptureAggregator()

        val ready = aggregator.append("Life is short.")

        assertEquals("Life is short.", ready)
    }

    @Test
    fun `an idle buffer is flushed`() {
        var now = 1_000L
        val aggregator = CaptureAggregator(idleFlushMs = 500) { now }

        assertNull(aggregator.append("a fragment without a terminator"))

        now += 200
        assertNull(aggregator.flushIfIdle())

        now += 400
        assertEquals("a fragment without a terminator", aggregator.flushIfIdle())
    }

    @Test
    fun `the buffer never grows without a bound`() {
        val aggregator = CaptureAggregator(maxChunkChars = 32)

        var ready: String? = null
        val long = "x".repeat(100)
        ready = aggregator.append(long)

        assertNotNull(ready)
        assertEquals(32, ready!!.length)
    }

    @Test
    fun `a huge fragment does not stay in memory`() {
        // The buffer is drained one chunk at a time, so a single huge
        // fragment must not stay in the buffer.
        val aggregator = CaptureAggregator(maxChunkChars = 32)

        val ready = aggregator.append("x".repeat(100_000))

        assertNotNull(ready)
        assertEquals(32, ready!!.length)
        // The remainder is bounded, not the whole fragment.
        assertTrue(aggregator.pendingLength <= 128)
    }

    @Test
    fun `the chunk limit is clamped to a sane minimum`() {
        // A limit below the minimum must not produce empty or
        // unbounded chunks.
        val aggregator = CaptureAggregator(maxChunkChars = 1)

        val ready = aggregator.append("y".repeat(100))

        assertNotNull(ready)
        assertEquals(32, ready!!.length)
    }

    @Test
    fun `reset discards the buffer`() {
        val aggregator = CaptureAggregator()

        aggregator.append("something")
        aggregator.reset()

        assertNull(aggregator.flushIfIdle())
        assertEquals(0, aggregator.pendingLength)
    }
}
