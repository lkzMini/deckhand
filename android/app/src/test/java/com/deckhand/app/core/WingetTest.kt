package com.deckhand.app.core

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class WingetTest {
    private val body = """{"phase":"idle","scannedAtUtc":"2026-12-22T10:00:00Z","cancelling":false,"items":[
        {"id":"A.One","name":"One","installedVersion":"1","availableVersion":"2","status":"available"},
        {"id":"B.Two","name":"Two","installedVersion":"< 3","availableVersion":"4","status":"failed","error":"app_in_use"},
        {"id":"C.Three","name":"Three","installedVersion":"5","availableVersion":"6","status":"done"}]}"""
    private val state = WingetCodec.parse(body)!!

    @Test
    fun parsesItems() {
        assertTrue(state.scanned)
        assertEquals(3, state.items.size)
        assertEquals("< 3 → 4", UpdateLogic.versions(state.items[1]))
        assertEquals("The app is in use. Close it on the PC and try again.", UpdateLogic.statusText(state.items[1]))
        assertNull(UpdateLogic.statusText(state.items[0]))
        assertNull(WingetCodec.parse(body.replace("\"done\"", "\"other\"")))
    }

    @Test
    fun onlyPendingUpdatesCanBeSelected() {
        assertEquals(setOf("A.One", "B.Two"), UpdateLogic.selectableIds(state))
        assertEquals(setOf("A.One"), UpdateLogic.prune(state, setOf("A.One", "C.Three", "Gone.App")))
        assertTrue(UpdateLogic.selectableIds(state.copy(phase = WingetPhase.UPGRADING)).isEmpty())
    }

    @Test
    fun confirmationNeedsAValidSelection() {
        assertNull(UpdateLogic.confirmation(state, emptySet()))
        assertNull(UpdateLogic.confirmation(state, setOf("A.One", "Gone.App")))
        val confirmation = UpdateLogic.confirmation(state, setOf("A.One"))!!
        assertTrue(confirmation.message.contains("• One"))
        assertFalse(confirmation.message.contains("Two"))
    }

    @Test
    fun updatingEverythingNeedsSecondConfirmation() {
        val all = setOf("A.One", "B.Two")
        assertTrue(UpdateLogic.isEverything(state, all))
        assertNotNull(UpdateLogic.everythingConfirmation(state, all))
        assertFalse(UpdateLogic.isEverything(state, setOf("A.One")))
        assertNull(UpdateLogic.everythingConfirmation(state, setOf("A.One")))
        // A single pending update is a normal selection.
        val single = state.copy(items = state.items.take(1))
        assertFalse(UpdateLogic.isEverything(single, setOf("A.One")))
    }

    @Test
    fun encodesTheSelection() {
        val json = JSONObject(WingetCodec.upgradeBody(listOf("A.One"), confirmAll = false))
        assertEquals("A.One", json.getJSONArray("ids").getString(0))
        assertTrue(json.getBoolean("confirm"))
        assertFalse(json.getBoolean("confirmAll"))
    }

    @Test
    fun summarizesProgress() {
        assertNull(UpdateLogic.summary(state))
        val items = listOf(
            state.items[0].copy(status = UpdateStatus.UPGRADING),
            state.items[1].copy(status = UpdateStatus.QUEUED),
        )
        val running = state.copy(phase = WingetPhase.UPGRADING, items = items)
        assertEquals("Updating One. 1 more to go.", UpdateLogic.summary(running))
        assertEquals("Finishing One. The rest is skipped.", UpdateLogic.summary(running.copy(cancelling = true)))
    }
}
