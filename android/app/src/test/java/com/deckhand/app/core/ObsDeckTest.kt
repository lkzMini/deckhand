package com.deckhand.app.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ObsDeckTest {
    private val connectedBody = """
        {"connection":"connected","streamMode":{"configured":true,"running":false,"steps":[]},
         "stream":{"active":false,"reconnecting":false,"durationMs":0},
         "record":{"active":true,"paused":false,"durationMs":3723000},
         "virtualCameraActive":true,"currentSceneId":"s2",
         "scenes":[{"id":"s1","name":"Intro"},{"id":"s2","name":"Game"}],
         "inputs":[{"id":"i1","name":"Mic","muted":true}]}
    """.trimIndent()

    private val streamMode = StreamMode(configured = true, running = false, steps = emptyList())
    private val studio = ObsCodec.parse(connectedBody)!!.studio!!

    @Test
    fun parsesConnectedState() {
        assertTrue(studio.recording)
        assertFalse(studio.replayBufferActive)
        assertTrue(studio.virtualCameraActive)
        assertEquals("s2", studio.currentSceneId)
        assertEquals(listOf("Intro", "Game"), studio.scenes.map { it.name })
        assertTrue(studio.inputs.single().muted)
    }

    @Test
    fun parsesDisconnectedStatesWithoutStudio() {
        val deck = ObsCodec.parse("""{"connection":"notRunning","streamMode":{"configured":false,"running":false,"steps":[]}}""")
        assertEquals(ObsConnection.NOT_RUNNING, deck?.connection)
        assertNull(deck?.studio)
    }

    @Test
    fun rejectsIncompleteOrUnknownState() {
        assertNull(ObsCodec.parse(""))
        assertNull(ObsCodec.parse("""{"connection":"new"}"""))
        assertNull(ObsCodec.parse("""{"connection":"connected"}"""))
        assertNull(ObsCodec.parse(connectedBody.replace("\"muted\":true", "\"muted\":\"true\"")))
        assertNull(ObsCodec.parse(connectedBody.replace("\"active\":true,", "")))
    }

    @Test
    fun tilesShowLiveState() {
        val tiles = DeckTiles.build(studio, streamMode, emptySet(), live = true).associateBy { it.key }
        assertEquals("REC 1:02:03", tiles.getValue("record").status)
        assertEquals(TileTone.LIVE, tiles.getValue("record").tone)
        assertEquals("Off", tiles.getValue("stream").status)
        assertTrue(tiles.getValue("pause").enabled)
        assertEquals("Muted", tiles.getValue("input:i1").status)
        assertEquals(TileTone.ACTIVE, tiles.getValue("scene:s2").tone)
        assertEquals(TileTone.NORMAL, tiles.getValue("scene:s1").tone)
    }

    @Test
    fun tilesAreDisabledWhenBusyStaleOrNotApplicable() {
        val busy = DeckTiles.build(studio, streamMode, setOf("record"), live = true).associateBy { it.key }
        assertTrue(busy.getValue("record").busy)
        assertFalse(busy.getValue("record").enabled)
        assertTrue(busy.getValue("stream").enabled)

        assertTrue(DeckTiles.build(studio, streamMode, emptySet(), live = false).none { it.enabled })

        val idle = studio.copy(recording = false)
        assertFalse(DeckTiles.build(idle, streamMode, emptySet(), live = true).first { it.key == "pause" }.enabled)
        assertNull(DeckTiles.command(deck(idle), "pause"))
    }

    @Test
    fun onlyStreamChangesAndStoppingARecordingNeedConfirmation() {
        val idle = studio.copy(recording = false)
        assertConfirmed(idle, "stream", "/api/obs/stream/start")
        assertConfirmed(studio.copy(streaming = true), "stream", "/api/obs/stream/stop")
        assertConfirmed(studio.copy(reconnecting = true), "stream", "/api/obs/stream/stop")
        assertConfirmed(studio, "record", "/api/obs/record/stop")

        assertDirect(idle, "record", "/api/obs/record/start")
        assertDirect(studio, "pause", "/api/obs/record/pause")
        assertDirect(studio.copy(recordPaused = true), "pause", "/api/obs/record/resume")
        assertDirect(studio, "input:i1", "/api/obs/inputs/i1/unmute")
        assertDirect(studio, "scene:s1", "/api/obs/scenes/s1/activate")
        assertNull(DeckTiles.command(deck(studio), "scene:gone"))
        assertNull(DeckTiles.command(deck(studio), "unknown"))
    }

    @Test
    fun noticeMentionsOutputsThatBlockClosing() {
        assertNotNull(DeckTiles.notice(studio))
        assertNull(DeckTiles.notice(studio.copy(virtualCameraActive = false)))
    }

    private fun assertConfirmed(state: ObsStudio, key: String, path: String) {
        val command = DeckTiles.command(deck(state), key)
        assertEquals(path, command?.path)
        assertNotNull(command?.confirmation)
    }

    private fun assertDirect(state: ObsStudio, key: String, path: String) {
        val command = DeckTiles.command(deck(state), key)
        assertEquals(path, command?.path)
        assertNull(command?.confirmation)
    }

    private fun deck(studio: ObsStudio?, mode: StreamMode = streamMode) =
        ObsDeck(if (studio == null) ObsConnection.NOT_RUNNING else ObsConnection.CONNECTED, studio, mode)

    @Test
    fun streamModeIsOfferedOnlyWhenItCanRun() {
        val idle = studio.copy(recording = false)
        val path = "/api/obs/stream-mode/start"
        assertEquals(path, DeckTiles.command(deck(null), "streamMode")?.path)
        assertEquals(path, DeckTiles.command(deck(idle), "streamMode")?.path)
        assertNull(DeckTiles.command(deck(studio), "streamMode"))
        assertNull(DeckTiles.command(deck(idle.copy(reconnecting = true)), "streamMode"))
        assertNull(DeckTiles.command(deck(idle, streamMode.copy(running = true)), "streamMode"))
        assertNull(DeckTiles.command(deck(null, streamMode.copy(configured = false)), "streamMode"))

        val hidden = DeckTiles.build(idle, streamMode.copy(configured = false), emptySet(), live = true)
        assertTrue(hidden.none { it.key == "streamMode" })
    }

    @Test
    fun streamModeReportsProgressAndFailures() {
        val body = """{"connection":"notRunning","streamMode":{"configured":true,"running":true,"steps":[
            {"name":"OBS Studio","status":"running"},{"name":"Discord","status":"pending"}]}}"""
        val running = ObsCodec.parse(body)!!.streamMode
        assertEquals("Preparing the PC: OBS Studio…", DeckTiles.streamModeNotice(running))
        assertFalse(running.failed)

        val failed = StreamMode(
            true,
            false,
            listOf(
                StreamModeStep("OBS Studio", StepStatus.DONE, null),
                StreamModeStep("Scene \"A\"", StepStatus.FAILED, "obs_scene_not_found"),
            ),
        )
        assertTrue(failed.failed)
        assertEquals("Scene \"A\": That scene is no longer in OBS.", DeckTiles.streamModeNotice(failed))
        assertNull(DeckTiles.streamModeNotice(streamMode))
    }

    @Test
    fun thePcChoosesWhichDeckButtonsExistAndTheirNames() {
        val body = connectedBody.replace(
            "\"currentSceneId\"",
            "\"actions\":[{\"id\":\"record\",\"label\":\"Tape\"},{\"id\":\"stream\"}],\"currentSceneId\"",
        )
        val tiles = DeckTiles.build(ObsCodec.parse(body)!!.studio!!, streamMode, emptySet(), live = true)

        assertEquals(listOf("record", "stream"), tiles.map { it.key }.filter { ':' !in it })
        assertEquals("Tape", tiles.first().title)
    }

    @Test
    fun closingObsAsksFirstAndIsNotOfferedWhileSomethingRuns() {
        assertNull(DeckTiles.command(ObsCodec.parse(connectedBody)!!, DeckTiles.KEY_CLOSE_OBS))
        val idle = connectedBody
            .replace("\"active\":true", "\"active\":false")
            .replace("\"virtualCameraActive\":true", "\"virtualCameraActive\":false")

        val command = DeckTiles.command(ObsCodec.parse(idle)!!, DeckTiles.KEY_CLOSE_OBS)!!

        assertEquals("/api/apps/obs/close", command.path)
        assertNotNull(command.confirmation)
    }
}
