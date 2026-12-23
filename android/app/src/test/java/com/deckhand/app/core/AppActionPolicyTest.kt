package com.deckhand.app.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AppActionPolicyTest {
    private val claude = AppItem("claude", "Claude", running = true, closeBehavior = "minimizeToTray", forceCloseAllowed = true)
    private val discord = AppItem("discord", "Discord", running = true, closeBehavior = "gracefulExit", forceCloseAllowed = true)
    private val obsRunning = AppItem("obs", "OBS Studio", running = true, closeBehavior = "gracefulOnly", forceCloseAllowed = false)
    private val obsStopped = obsRunning.copy(running = false)

    @Test
    fun forceCloseIsOnlyOfferedWhenServerForbidsNothing() {
        assertTrue(AppActionPolicy.canOfferForceClose(claude))
        assertTrue(AppActionPolicy.canOfferForceClose(discord))
        assertFalse(AppActionPolicy.canOfferForceClose(obsRunning))
        assertFalse(AppActionPolicy.canOfferForceClose(obsStopped))
    }

    @Test
    fun actionAvailabilityFollowsRunningStateAndPolicy() {
        assertTrue(AppActionPolicy.canInvoke(claude, AppAction.LAUNCH))
        assertTrue(AppActionPolicy.canInvoke(claude, AppAction.CLOSE))
        assertTrue(AppActionPolicy.canInvoke(claude, AppAction.FORCE_CLOSE))

        val stopped = claude.copy(running = false)
        assertTrue(AppActionPolicy.canInvoke(stopped, AppAction.LAUNCH))
        assertFalse(AppActionPolicy.canInvoke(stopped, AppAction.CLOSE))
        assertFalse(AppActionPolicy.canInvoke(stopped, AppAction.FORCE_CLOSE))

        assertTrue(AppActionPolicy.canInvoke(obsRunning, AppAction.CLOSE))
        assertFalse(AppActionPolicy.canInvoke(obsRunning, AppAction.FORCE_CLOSE))
    }

    @Test
    fun confirmsObsCloseAndEveryForceCloseButNotLaunchOrOrdinaryClose() {
        assertFalse(AppActionPolicy.requiresConfirmation(claude, AppAction.LAUNCH))
        assertFalse(AppActionPolicy.requiresConfirmation(discord, AppAction.CLOSE))
        assertNull(AppActionPolicy.confirmationMessage(claude, AppAction.LAUNCH))
        assertNull(AppActionPolicy.confirmationMessage(discord, AppAction.CLOSE))

        assertTrue(AppActionPolicy.requiresConfirmation(obsRunning, AppAction.CLOSE))
        val obsClose = AppActionPolicy.confirmationMessage(obsRunning, AppAction.CLOSE)
        assertNotNull(obsClose)
        assertTrue(obsClose!!.contains("OBS Studio"))
        assertTrue(obsClose.contains("recording or streaming"))

        assertTrue(AppActionPolicy.requiresConfirmation(claude, AppAction.FORCE_CLOSE))
        val force = AppActionPolicy.confirmationMessage(claude, AppAction.FORCE_CLOSE)
        assertNotNull(force)
        assertTrue(force!!.contains("Unsaved work"))
        assertEquals("Force close", AppActionPolicy.confirmationPositiveLabel(AppAction.FORCE_CLOSE))
        assertEquals("Confirm force close", AppActionPolicy.confirmationTitle(AppAction.FORCE_CLOSE))
        assertEquals("Close", AppActionPolicy.confirmationPositiveLabel(AppAction.CLOSE))
    }

    @Test
    fun appliesActionResultsToMatchingAppOnly() {
        val apps = listOf(claude, obsRunning)
        val updated = AppListLogic.applyActionResult(apps, ActionResult("claude", false, "forceClosed"))
        assertEquals(claude.copy(running = false), updated[0])
        assertEquals(obsRunning, updated[1])
        assertEquals(apps, AppListLogic.applyActionResult(apps, ActionResult("missing", false, "closed")))
    }

    @Test
    fun describesAllSuccessOutcomesClearly() {
        assertEquals("Claude launched.", AppListLogic.successMessage("Claude", AppAction.LAUNCH, "started"))
        assertEquals("Claude brought to the front.", AppListLogic.successMessage("Claude", AppAction.LAUNCH, "broughtToFront"))
        assertTrue(AppListLogic.successMessage("Claude", AppAction.LAUNCH, "alreadyRunning").contains("no second instance"))
        assertEquals("Discord closed.", AppListLogic.successMessage("Discord", AppAction.CLOSE, "closed"))
        assertTrue(AppListLogic.successMessage("Discord", AppAction.CLOSE, "runningInTray").contains("tray"))
        assertTrue(AppListLogic.successMessage("OBS Studio", AppAction.CLOSE, "stillRunning").contains("still running"))
        assertEquals("OBS Studio was already stopped.", AppListLogic.successMessage("OBS Studio", AppAction.CLOSE, "alreadyStopped"))
        assertEquals("Claude force closed.", AppListLogic.successMessage("Claude", AppAction.FORCE_CLOSE, "forceClosed"))
        assertEquals("Claude was already stopped.", AppListLogic.successMessage("Claude", AppAction.FORCE_CLOSE, "alreadyStopped"))
    }

    @Test
    fun actionGateRejectsDuplicateInFlightActionsAndClearsOnNewSession() {
        val gate = ActionGate()
        assertTrue(gate.tryStart("claude"))
        assertFalse(gate.tryStart("claude"))
        assertTrue(gate.tryStart("obs"))
        assertTrue(gate.isBusy("claude"))
        assertEquals(setOf("claude", "obs"), gate.busyIds())

        gate.finish("claude")
        assertFalse(gate.isBusy("claude"))
        assertTrue(gate.tryStart("claude"))
        assertEquals(setOf("claude", "obs"), gate.busyIds())

        gate.clear()
        assertTrue(gate.busyIds().isEmpty())
        assertTrue(gate.tryStart("claude"))
    }
}
