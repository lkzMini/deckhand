package com.deckhand.app.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class LiveStateTest {
    private val state = LiveState<String>()
    private val failure = ApiFailure("offline")

    @Test
    fun onlyOnePollRunsAtATime() {
        val token = state.beginPoll()!!
        assertNull(state.beginPoll())
        assertTrue(state.finishPoll(token, "a", null))
        assertEquals("a", state.value)
        assertFalse(state.polling)
    }

    @Test
    fun failureKeepsLastValueButMarksItStale() {
        state.finishPoll(state.beginPoll()!!, "a", null)
        state.finishPoll(state.beginPoll()!!, null, failure)
        assertEquals("a", state.value)
        assertTrue(state.stale)
        assertEquals(1, state.consecutiveFailures)

        state.finishPoll(state.beginPoll()!!, "b", null)
        assertFalse(state.stale)
        assertEquals(0, state.consecutiveFailures)
    }

    @Test
    fun unreadableResponseCountsAsFailure() {
        state.finishPoll(state.beginPoll()!!, null, null)
        assertEquals(ErrorMapper.invalidResponseMessage(), state.failure?.message)
    }

    @Test
    fun pollThatOverlapsACommandIsDropped() {
        val before = state.beginPoll()!!
        assertTrue(state.beginCommand("mute"))
        assertFalse(state.beginCommand("mute"))
        assertEquals(setOf("mute"), state.busyKeys)
        assertFalse(state.finishPoll(before, "old", null))

        val during = state.beginPoll()!!
        state.finishCommand("mute", "new")
        assertFalse(state.finishPoll(during, "old", null))
        assertEquals("new", state.value)
        assertTrue(state.busyKeys.isEmpty())
    }

    @Test
    fun resetDropsEverythingIncludingAPollInFlight() {
        state.finishPoll(state.beginPoll()!!, "a", null)
        val token = state.beginPoll()!!
        state.beginCommand("x")
        state.reset()
        assertNull(state.value)
        assertTrue(state.busyKeys.isEmpty())
        assertFalse(state.finishPoll(token, "other pc", null))
        assertNull(state.value)
    }

    @Test
    fun pollingBacksOffAndStopsWhenTheUserMustAct() {
        assertEquals(1000L, PollPolicy.nextDelayMs(1000, 0, null))
        assertEquals(2000L, PollPolicy.nextDelayMs(1000, 1, failure))
        assertEquals(8000L, PollPolicy.nextDelayMs(1000, 3, failure))
        assertEquals(15000L, PollPolicy.nextDelayMs(1000, 50, failure))
        assertNull(PollPolicy.nextDelayMs(1000, 1, ApiFailure("revoked", stopsPolling = true)))
    }
}
