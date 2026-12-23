package com.deckhand.app.core

enum class ObsConnection(val wireName: String) {
    CONNECTED("connected"),
    NOT_RUNNING("notRunning"),
    PASSWORD_REQUIRED("passwordRequired"),
    AUTHENTICATION_FAILED("authenticationFailed"),
    UNAVAILABLE("unavailable"),
}

data class ObsScene(val id: String, val name: String)

data class ObsInput(val id: String, val name: String, val muted: Boolean)

data class ObsStudio(
    val streaming: Boolean,
    val reconnecting: Boolean,
    val streamDurationMs: Long,
    val recording: Boolean,
    val recordPaused: Boolean,
    val recordDurationMs: Long,
    val replayBufferActive: Boolean,
    val virtualCameraActive: Boolean,
    val currentSceneId: String?,
    val scenes: List<ObsScene>,
    val inputs: List<ObsInput>,
)

/** [studio] is present exactly when [connection] is CONNECTED. */
data class ObsDeck(val connection: ObsConnection, val studio: ObsStudio?)

object ObsCodec {
    fun parse(body: String): ObsDeck? {
        val root = Json.parseObjectOrNull(body) ?: return null
        val name = root.requiredNonBlankString("connection") ?: return null
        val connection = enumValues<ObsConnection>().firstOrNull { it.wireName == name } ?: return null
        if (connection != ObsConnection.CONNECTED) return ObsDeck(connection, null)

        val stream = root.optJSONObject("stream") ?: return null
        val record = root.optJSONObject("record") ?: return null
        val scenes = root.requiredList("scenes") { item ->
            ObsScene(
                item.requiredNonBlankString("id") ?: return@requiredList null,
                item.optionalString("name") ?: return@requiredList null,
            )
        } ?: return null
        val inputs = root.requiredList("inputs") { item ->
            ObsInput(
                item.requiredNonBlankString("id") ?: return@requiredList null,
                item.optionalString("name") ?: return@requiredList null,
                item.requiredBoolean("muted") ?: return@requiredList null,
            )
        } ?: return null
        return ObsDeck(
            connection,
            ObsStudio(
                streaming = stream.requiredBoolean("active") ?: return null,
                reconnecting = stream.requiredBoolean("reconnecting") ?: return null,
                streamDurationMs = stream.requiredLong("durationMs") ?: return null,
                recording = record.requiredBoolean("active") ?: return null,
                recordPaused = record.requiredBoolean("paused") ?: return null,
                recordDurationMs = record.requiredLong("durationMs") ?: return null,
                replayBufferActive = root.requiredBoolean("replayBufferActive") ?: false,
                virtualCameraActive = root.requiredBoolean("virtualCameraActive") ?: false,
                currentSceneId = root.optionalString("currentSceneId"),
                scenes = scenes,
                inputs = inputs,
            ),
        )
    }
}

enum class TileIcon { STREAM, RECORD, PAUSE, RESUME, MICROPHONE, MICROPHONE_OFF, SCENE }

/** NORMAL is available but off, ACTIVE is selected, LIVE is on air, WARNING needs attention. */
enum class TileTone { NORMAL, ACTIVE, LIVE, WARNING }

data class DeckTile(
    val key: String,
    val icon: TileIcon,
    val title: String,
    val status: String,
    val tone: TileTone,
    val enabled: Boolean,
    val busy: Boolean,
)

/** One request for a tile tap. [confirmation] is null when no dialog is needed. */
data class DeckCommand(val key: String, val path: String, val confirmation: Confirmation?)

data class Confirmation(val title: String, val message: String, val positiveLabel: String)

/** Decides what the deck shows and what each tap does, from the last state the PC reported. */
object DeckTiles {
    const val KEY_STREAM = "stream"
    const val KEY_RECORD = "record"
    const val KEY_PAUSE = "pause"
    private const val SCENE_PREFIX = "scene:"
    private const val INPUT_PREFIX = "input:"

    /** Tiles are disabled while the state is not live, so a tap never acts on outdated information. */
    fun build(studio: ObsStudio, busyKeys: Set<String>, live: Boolean): List<DeckTile> {
        val tiles = ArrayList<DeckTile>(3 + studio.scenes.size + studio.inputs.size)
        fun add(key: String, icon: TileIcon, title: String, status: String, tone: TileTone, enabled: Boolean = true) {
            val busy = key in busyKeys
            tiles.add(DeckTile(key, icon, title, status, tone, enabled && live && !busy, busy))
        }

        when {
            studio.reconnecting ->
                add(KEY_STREAM, TileIcon.STREAM, "Stream", "Reconnecting…", TileTone.WARNING)
            studio.streaming ->
                add(KEY_STREAM, TileIcon.STREAM, "Stream", "LIVE ${duration(studio.streamDurationMs)}", TileTone.LIVE)
            else -> add(KEY_STREAM, TileIcon.STREAM, "Stream", "Off", TileTone.NORMAL)
        }
        when {
            studio.recordPaused ->
                add(KEY_RECORD, TileIcon.RECORD, "Record", "Paused ${duration(studio.recordDurationMs)}", TileTone.WARNING)
            studio.recording ->
                add(KEY_RECORD, TileIcon.RECORD, "Record", "REC ${duration(studio.recordDurationMs)}", TileTone.LIVE)
            else -> add(KEY_RECORD, TileIcon.RECORD, "Record", "Off", TileTone.NORMAL)
        }
        if (studio.recordPaused) {
            add(KEY_PAUSE, TileIcon.RESUME, "Resume", "Recording paused", TileTone.WARNING)
        } else {
            val status = if (studio.recording) "Recording" else "Not recording"
            add(KEY_PAUSE, TileIcon.PAUSE, "Pause", status, TileTone.NORMAL, enabled = studio.recording)
        }
        for (input in studio.inputs) {
            val icon = if (input.muted) TileIcon.MICROPHONE_OFF else TileIcon.MICROPHONE
            val tone = if (input.muted) TileTone.WARNING else TileTone.NORMAL
            add(INPUT_PREFIX + input.id, icon, input.name, if (input.muted) "Muted" else "On", tone)
        }
        for (scene in studio.scenes) {
            val current = scene.id == studio.currentSceneId
            val tone = if (current) TileTone.ACTIVE else TileTone.NORMAL
            add(SCENE_PREFIX + scene.id, TileIcon.SCENE, scene.name, if (current) "Current scene" else "Scene", tone)
        }
        return tiles
    }

    /** Null when the tile no longer applies, for example after the recording was stopped on the PC. */
    fun command(studio: ObsStudio, key: String): DeckCommand? = when {
        key == KEY_STREAM && (studio.streaming || studio.reconnecting) -> DeckCommand(
            key,
            "/api/obs/stream/stop",
            Confirmation("Stop streaming?", "The live stream ends for everyone watching.", "Stop stream"),
        )
        key == KEY_STREAM -> DeckCommand(
            key,
            "/api/obs/stream/start",
            Confirmation(
                "Go live?",
                "OBS starts streaming right away with ${sceneText(studio)}.",
                "Start stream",
            ),
        )
        key == KEY_RECORD && studio.recording -> DeckCommand(
            key,
            "/api/obs/record/stop",
            Confirmation("Stop recording?", "The recording is finished and saved on the PC.", "Stop recording"),
        )
        key == KEY_RECORD -> DeckCommand(key, "/api/obs/record/start", null)
        key == KEY_PAUSE && studio.recordPaused -> DeckCommand(key, "/api/obs/record/resume", null)
        key == KEY_PAUSE && studio.recording -> DeckCommand(key, "/api/obs/record/pause", null)
        key.startsWith(INPUT_PREFIX) -> studio.inputs.firstOrNull { INPUT_PREFIX + it.id == key }?.let { input ->
            val action = if (input.muted) "unmute" else "mute"
            DeckCommand(key, "/api/obs/inputs/${ApiCodec.pathSegment(input.id)}/$action", null)
        }
        key.startsWith(SCENE_PREFIX) -> studio.scenes.firstOrNull { SCENE_PREFIX + it.id == key }?.let { scene ->
            DeckCommand(key, "/api/obs/scenes/${ApiCodec.pathSegment(scene.id)}/activate", null)
        }
        else -> null
    }

    /** Outputs that Deckhand cannot control but that keep OBS from being closed. */
    fun notice(studio: ObsStudio): String? = when {
        studio.replayBufferActive && studio.virtualCameraActive -> "Replay buffer and virtual camera are active in OBS."
        studio.replayBufferActive -> "Replay buffer is active in OBS."
        studio.virtualCameraActive -> "Virtual camera is active in OBS."
        else -> null
    }

    fun connectionMessage(connection: ObsConnection): String = when (connection) {
        ObsConnection.CONNECTED -> "Connected to OBS."
        ObsConnection.NOT_RUNNING -> "OBS is not running on the PC."
        ObsConnection.PASSWORD_REQUIRED ->
            "OBS needs its WebSocket password. On the PC, open the Deckhand tray menu and choose OBS connection."
        ObsConnection.AUTHENTICATION_FAILED ->
            "OBS rejected the saved password. On the PC, open the Deckhand tray menu and choose OBS connection."
        ObsConnection.UNAVAILABLE ->
            "OBS is running but did not answer. In OBS, open Tools > WebSocket Server Settings and enable the server on port 4455."
    }

    fun duration(milliseconds: Long): String {
        val seconds = maxOf(0L, milliseconds / 1000)
        val minutes = seconds / 60 % 60
        val rest = seconds % 60
        return "${seconds / 3600}:${two(minutes)}:${two(rest)}"
    }

    private fun sceneText(studio: ObsStudio): String {
        val scene = studio.scenes.firstOrNull { it.id == studio.currentSceneId }
        return if (scene == null) "the current scene" else "the scene \"${scene.name}\""
    }

    private fun two(value: Long): String = value.toString().padStart(2, '0')
}
