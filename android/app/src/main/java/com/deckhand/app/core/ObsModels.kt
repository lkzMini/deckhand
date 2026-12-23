package com.deckhand.app.core

import org.json.JSONObject

enum class ObsConnection(val wireName: String) {
    CONNECTED("connected"),
    NOT_RUNNING("notRunning"),
    PASSWORD_REQUIRED("passwordRequired"),
    AUTHENTICATION_FAILED("authenticationFailed"),
    UNAVAILABLE("unavailable"),
}

data class ObsScene(val id: String, val name: String)

data class ObsInput(val id: String, val name: String, val muted: Boolean)

/** One of the deck buttons that the PC shows, in its order, with its own name if renamed. */
data class ObsAction(val id: String, val label: String? = null) {
    companion object {
        val ALL = listOf("stream", "record", "pause", "streamMode").map { ObsAction(it) }
    }
}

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
    val actions: List<ObsAction> = ObsAction.ALL,
) {
    val onAir: Boolean
        get() = streaming || reconnecting || recording
}

enum class StepStatus(val wireName: String) {
    PENDING("pending"),
    RUNNING("running"),
    DONE("done"),
    FAILED("failed"),
}

data class StreamModeStep(val name: String, val status: StepStatus, val errorCode: String?)

/** Set up on the PC. Steps are those of the current or a very recent run. */
data class StreamMode(val configured: Boolean, val running: Boolean, val steps: List<StreamModeStep>) {
    val failed: Boolean
        get() = !running && steps.any { it.status == StepStatus.FAILED }
}

/** [studio] is present exactly when [connection] is CONNECTED. */
data class ObsDeck(val connection: ObsConnection, val studio: ObsStudio?, val streamMode: StreamMode)

object ObsCodec {
    fun parse(body: String): ObsDeck? {
        val root = Json.parseObjectOrNull(body) ?: return null
        val name = root.requiredNonBlankString("connection") ?: return null
        val connection = enumValues<ObsConnection>().firstOrNull { it.wireName == name } ?: return null
        val streamMode = parseStreamMode(root.optJSONObject("streamMode") ?: return null) ?: return null
        if (connection != ObsConnection.CONNECTED) return ObsDeck(connection, null, streamMode)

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
                actions = if (!root.has("actions")) {
                    ObsAction.ALL
                } else {
                    root.requiredList("actions") { item ->
                        ObsAction(
                            item.requiredNonBlankString("id") ?: return@requiredList null,
                            item.optionalString("label"),
                        )
                    } ?: return null
                },
            ),
            streamMode,
        )
    }

    private fun parseStreamMode(item: JSONObject): StreamMode? {
        val steps = item.requiredList("steps") { step ->
            val status = step.requiredNonBlankString("status")
            StreamModeStep(
                step.requiredNonBlankString("name") ?: return@requiredList null,
                enumValues<StepStatus>().firstOrNull { it.wireName == status } ?: return@requiredList null,
                step.optionalString("error"),
            )
        } ?: return null
        return StreamMode(
            item.requiredBoolean("configured") ?: return null,
            item.requiredBoolean("running") ?: return null,
            steps,
        )
    }
}

enum class TileIcon {
    STREAM,
    RECORD,
    PAUSE,
    RESUME,
    STREAM_MODE,
    MICROPHONE,
    MICROPHONE_OFF,
    SCENE,
    VOLUME,
    VOLUME_OFF,
    PLAY_PAUSE,
    PREVIOUS,
    NEXT,
    STOP,
    SEND,
    UPDATES,
    LOCK,
    SLEEP,
    RESTART,
    POWER,
}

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
    const val KEY_STREAM_MODE = "streamMode"
    const val KEY_CLOSE_OBS = "closeObs"
    private const val SCENE_PREFIX = "scene:"
    private const val INPUT_PREFIX = "input:"

    /** Tiles are disabled while the state is not live, so a tap never acts on outdated information. */
    fun build(
        studio: ObsStudio,
        streamMode: StreamMode,
        busyKeys: Set<String>,
        live: Boolean,
    ): List<DeckTile> {
        val tiles = ArrayList<DeckTile>(4 + studio.scenes.size + studio.inputs.size)
        fun add(key: String, icon: TileIcon, title: String, status: String, tone: TileTone, enabled: Boolean = true) {
            val busy = key in busyKeys
            tiles.add(DeckTile(key, icon, title, status, tone, enabled && live && !busy, busy))
        }

        for (action in studio.actions) {
            when (action.id) {
                KEY_STREAM -> {
                    when {
                        studio.reconnecting ->
                            add(KEY_STREAM, TileIcon.STREAM, action.label ?: Texts.get("obs_models.stream"), Texts.get("obs_models.reconnecting"), TileTone.WARNING)
                        studio.streaming ->
                            add(KEY_STREAM, TileIcon.STREAM, action.label ?: Texts.get("obs_models.stream"), Texts.get("obs_models.live", duration(studio.streamDurationMs)), TileTone.LIVE)
                        else -> add(KEY_STREAM, TileIcon.STREAM, action.label ?: Texts.get("obs_models.stream"), Texts.get("obs_models.off"), TileTone.NORMAL)
                    }
                }
                KEY_RECORD -> {
                    when {
                        studio.recordPaused ->
                            add(KEY_RECORD, TileIcon.RECORD, action.label ?: Texts.get("obs_models.record"), Texts.get("obs_models.paused", duration(studio.recordDurationMs)), TileTone.WARNING)
                        studio.recording ->
                            add(KEY_RECORD, TileIcon.RECORD, action.label ?: Texts.get("obs_models.record"), Texts.get("obs_models.rec", duration(studio.recordDurationMs)), TileTone.LIVE)
                        else -> add(KEY_RECORD, TileIcon.RECORD, action.label ?: Texts.get("obs_models.record"), Texts.get("obs_models.off"), TileTone.NORMAL)
                    }
                }
                KEY_PAUSE -> {
                    if (studio.recordPaused) {
                        add(KEY_PAUSE, TileIcon.RESUME, action.label ?: Texts.get("obs_models.resume"), Texts.get("obs_models.recording_paused"), TileTone.WARNING)
                    } else {
                        val status = if (studio.recording) Texts.get("obs_models.recording") else Texts.get("obs_models.not_recording")
                        val title = action.label ?: Texts.get("obs_models.pause")
                        add(KEY_PAUSE, TileIcon.PAUSE, title, status, TileTone.NORMAL, enabled = studio.recording)
                    }
                }
                KEY_STREAM_MODE -> {
                    if (streamMode.configured) {
                        when {
                            streamMode.running ->
                                add(KEY_STREAM_MODE, TileIcon.STREAM_MODE, action.label ?: Texts.get("obs_models.stream_mode"), Texts.get("obs_models.preparing"), TileTone.ACTIVE, enabled = false)
                            studio.onAir ->
                                add(KEY_STREAM_MODE, TileIcon.STREAM_MODE, action.label ?: Texts.get("obs_models.stream_mode"), Texts.get("obs_models.obs_is_busy"), TileTone.NORMAL, enabled = false)
                            else -> add(KEY_STREAM_MODE, TileIcon.STREAM_MODE, action.label ?: Texts.get("obs_models.stream_mode"), Texts.get("obs_models.prepare_the_pc"), TileTone.NORMAL)
                        }
                    }
                }
            }
        }
        for (input in studio.inputs) {
            val icon = if (input.muted) TileIcon.MICROPHONE_OFF else TileIcon.MICROPHONE
            val tone = if (input.muted) TileTone.WARNING else TileTone.NORMAL
            add(INPUT_PREFIX + input.id, icon, input.name, if (input.muted) Texts.get("obs_models.muted") else Texts.get("obs_models.on"), tone)
        }
        for (scene in studio.scenes) {
            val current = scene.id == studio.currentSceneId
            val tone = if (current) TileTone.ACTIVE else TileTone.NORMAL
            add(SCENE_PREFIX + scene.id, TileIcon.SCENE, scene.name, if (current) Texts.get("obs_models.current_scene") else Texts.get("obs_models.scene"), tone)
        }
        return tiles
    }

    /** Null when the tile no longer applies, for example after the recording was stopped on the PC. */
    fun command(deck: ObsDeck, key: String): DeckCommand? {
        if (key == KEY_STREAM_MODE) {
            val possible = deck.streamMode.configured && !deck.streamMode.running && deck.studio?.onAir != true
            // It only prepares the PC and never starts the stream, so it needs no confirmation.
            return if (possible) DeckCommand(key, "/api/obs/stream-mode/start", null) else null
        }
        if (key == KEY_CLOSE_OBS) {
            // The PC checks again; this only avoids offering what it would refuse anyway.
            val studio = deck.studio ?: return null
            if (studio.onAir || studio.replayBufferActive || studio.virtualCameraActive) return null
            return DeckCommand(
                key,
                "/api/apps/obs/close",
                Confirmation(
                    Texts.get("obs_models.close_obs"),
                    Texts.get("obs_models.the_pc_refuses_if_obs_is"),
                    Texts.get("obs_models.close_obs_2"),
                ),
            )
        }
        return deck.studio?.let { command(it, key) }
    }

    private fun command(studio: ObsStudio, key: String): DeckCommand? = when {
        key == KEY_STREAM && (studio.streaming || studio.reconnecting) -> DeckCommand(
            key,
            "/api/obs/stream/stop",
            Confirmation(Texts.get("obs_models.stop_streaming"), Texts.get("obs_models.the_live_stream_ends_for_everyone"), Texts.get("obs_models.stop_stream")),
        )
        key == KEY_STREAM -> DeckCommand(
            key,
            "/api/obs/stream/start",
            Confirmation(
                Texts.get("obs_models.go_live"),
                Texts.get("obs_models.obs_starts_streaming_right_away_with", sceneText(studio)),
                Texts.get("obs_models.start_stream"),
            ),
        )
        key == KEY_RECORD && studio.recording -> DeckCommand(
            key,
            "/api/obs/record/stop",
            Confirmation(Texts.get("obs_models.stop_recording"), Texts.get("obs_models.the_recording_is_finished_and_saved"), Texts.get("obs_models.stop_recording_2")),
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
        studio.replayBufferActive && studio.virtualCameraActive -> Texts.get("obs_models.replay_buffer_and_virtual_camera_are")
        studio.replayBufferActive -> Texts.get("obs_models.replay_buffer_is_active_in_obs")
        studio.virtualCameraActive -> Texts.get("obs_models.virtual_camera_is_active_in_obs")
        else -> null
    }

    /** Progress of stream mode, or what went wrong in a run that just ended. */
    fun streamModeNotice(streamMode: StreamMode): String? {
        if (streamMode.running) {
            val step = streamMode.steps.firstOrNull { it.status == StepStatus.RUNNING } ?: return Texts.get("obs_models.preparing_the_pc")
            return Texts.get("obs_models.preparing_the_pc_2", step.name)
        }
        val failures = streamMode.steps.filter { it.status == StepStatus.FAILED }
        if (failures.isEmpty()) return null
        return failures.joinToString("\n") { "${it.name}: ${ErrorMapper.codeMessage(it.errorCode)}" }
    }

    fun connectionMessage(connection: ObsConnection): String = when (connection) {
        ObsConnection.CONNECTED -> Texts.get("obs_models.connected_to_obs")
        ObsConnection.NOT_RUNNING -> Texts.get("obs_models.obs_is_not_running_on_the")
        ObsConnection.PASSWORD_REQUIRED ->
            Texts.get("obs_models.obs_needs_its_websocket_password_on")
        ObsConnection.AUTHENTICATION_FAILED ->
            Texts.get("obs_models.obs_rejected_the_saved_password_on")
        ObsConnection.UNAVAILABLE ->
            Texts.get("obs_models.obs_is_running_but_did_not")
    }

    fun duration(milliseconds: Long): String {
        val seconds = maxOf(0L, milliseconds / 1000)
        val minutes = seconds / 60 % 60
        val rest = seconds % 60
        return "${seconds / 3600}:${two(minutes)}:${two(rest)}"
    }

    private fun sceneText(studio: ObsStudio): String {
        val scene = studio.scenes.firstOrNull { it.id == studio.currentSceneId }
        return if (scene == null) Texts.get("obs_models.the_current_scene") else Texts.get("obs_models.the_scene", scene.name)
    }

    private fun two(value: Long): String = value.toString().padStart(2, '0')
}
