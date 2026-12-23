package com.deckhand.app.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PcTest {
    private val body = """{"power":{},"audio":{"output":{"percent":30,"muted":false},"microphone":{"muted":true}}}"""
    private val state = PcCodec.parse(body)!!

    private fun tiles(state: PcState) = PcTiles.build(state, emptySet(), live = true).associateBy { it.key }

    @Test
    fun parsesState() {
        assertEquals(OutputVolume(30, false), state.output)
        assertEquals(true, state.microphoneMuted)
        assertNull(state.pendingPower)

        val pending = PcCodec.parse(
            """{"power":{"pending":{"action":"shutdown","secondsRemaining":12},
                "lastFailure":{"action":"sleep","error":"obs_recording"}},"audio":{}}""",
        )!!
        assertEquals(PendingPower(PowerAction.SHUT_DOWN, 12), pending.pendingPower)
        assertEquals(PowerAction.SLEEP, pending.powerFailure?.action)
        assertNull(pending.output)
    }

    @Test
    fun rejectsInvalidState() {
        assertNull(PcCodec.parse("{}"))
        assertNull(PcCodec.parse(body.replace("30", "130")))
        assertNull(PcCodec.parse(body.replace("\"power\":{}", "\"power\":{\"pending\":{\"action\":\"explode\"}}")))
    }

    @Test
    fun muteTilesToggle() {
        assertEquals("/api/audio/mute", PcTiles.command(state, "output")?.path)
        assertEquals("/api/audio/microphone/unmute", PcTiles.command(state, "microphone")?.path)
        assertEquals("Muted", tiles(state).getValue("microphone").status)
        assertNull(PcTiles.command(state.copy(output = null), "output"))
        assertFalse(tiles(state.copy(output = null)).getValue("output").enabled)
    }

    @Test
    fun everyPowerActionNeedsConfirmation() {
        for (action in enumValues<PowerAction>()) {
            val command = PcTiles.command(state, "power:${action.wireName}")
            assertEquals("/api/power/${action.wireName}", command?.path)
            assertNotNull(command?.confirmation)
        }
        assertNull(PcTiles.command(state, "power:other"))
        assertNull(PcTiles.command(state, "media:next")!!.confirmation)
    }

    @Test
    fun onlyLockIsPossibleWhilePowerActionIsPending() {
        val pending = state.copy(pendingPower = PendingPower(PowerAction.RESTART, 9))
        assertNull(PcTiles.command(pending, "power:restart"))
        assertNull(PcTiles.command(pending, "power:shutdown"))
        assertNotNull(PcTiles.command(pending, "power:lock"))
        assertEquals("The PC restarts in 9 s.", PcTiles.notice(pending))
        assertEquals(TileTone.WARNING, tiles(pending).getValue("power:restart").tone)
    }

    @Test
    fun explainsWhyPowerActionDidNotHappen() {
        assertNull(PcTiles.notice(state))
        assertEquals(
            "Shut down did not happen. OBS is recording. Stop the recording first.",
            PcTiles.notice(state.copy(powerFailure = PowerFailure(PowerAction.SHUT_DOWN, "obs_recording"))),
        )
    }

    @Test
    fun findsOnlyWebLinks() {
        assertEquals("https://example.com/a?b=1", ShareLogic.findLink("Look: https://example.com/a?b=1."))
        assertEquals("HTTP://example.com", ShareLogic.findLink("HTTP://example.com"))
        assertNull(ShareLogic.findLink("file:///C:/x.exe"))
        assertNull(ShareLogic.findLink("javascript:alert(1)"))
        assertNull(ShareLogic.findLink("https://bank.example@evil.example/"))
        assertNull(ShareLogic.findLink("https://"))
        assertNull(ShareLogic.findLink("just text"))
        assertNull(ShareLogic.findLink("https://example.com/" + "a".repeat(2100)))
    }

    @Test
    fun limitsText() {
        assertFalse(ShareLogic.canCopy(""))
        assertTrue(ShareLogic.canCopy("a".repeat(4000)))
        assertFalse(ShareLogic.canCopy("a".repeat(4001)))
    }
}
