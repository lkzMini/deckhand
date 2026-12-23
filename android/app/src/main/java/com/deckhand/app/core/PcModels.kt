package com.deckhand.app.core

import org.json.JSONObject

enum class PowerAction(val wireName: String, val title: String) {
    LOCK("lock", Texts.get("pc_models.lock")),
    SLEEP("sleep", Texts.get("pc_models.sleep")),
    RESTART("restart", Texts.get("pc_models.restart")),
    SHUT_DOWN("shutdown", Texts.get("pc_models.shut_down")),
}

data class PendingPower(val action: PowerAction, val secondsRemaining: Long)

data class PowerFailure(val action: PowerAction, val errorCode: String)

data class OutputVolume(val percent: Int, val muted: Boolean)

/** Null parts mean that the PC has no such default device. */
data class PcState(
    val pendingPower: PendingPower?,
    val powerFailure: PowerFailure?,
    val output: OutputVolume?,
    val microphoneMuted: Boolean?,
)

object PcCodec {
    fun parse(body: String): PcState? {
        val root = Json.parseObjectOrNull(body) ?: return null
        val power = root.optJSONObject("power") ?: return null
        val audio = root.optJSONObject("audio") ?: return null
        val pending = power.optJSONObject("pending")?.let {
            PendingPower(powerAction(it) ?: return null, it.requiredLong("secondsRemaining") ?: return null)
        }
        val failure = power.optJSONObject("lastFailure")?.let {
            PowerFailure(powerAction(it) ?: return null, it.requiredNonBlankString("error") ?: return null)
        }
        val output = audio.optJSONObject("output")?.let {
            val percent = it.requiredLong("percent")?.takeIf { value -> value in 0..100 } ?: return null
            OutputVolume(percent.toInt(), it.requiredBoolean("muted") ?: return null)
        }
        val microphoneMuted = audio.optJSONObject("microphone")?.let { it.requiredBoolean("muted") ?: return null }
        return PcState(pending, failure, output, microphoneMuted)
    }

    fun volumeBody(percent: Int): String = JSONObject().put("percent", percent.coerceIn(0, 100)).toString()

    private fun powerAction(item: JSONObject): PowerAction? {
        val name = item.optionalString("action")
        return enumValues<PowerAction>().firstOrNull { it.wireName == name }
    }
}

/** Tiles of the PC screen. Same rules as the deck: a tap acts on the last state the PC reported. */
object PcTiles {
    const val KEY_SEND = "send"
    const val KEY_UPDATES = "updates"
    const val KEY_CANCEL_POWER = "power:cancel"
    const val CANCEL_POWER_PATH = "/api/power/cancel"
    const val KEY_OUTPUT = "output"
    const val KEY_MICROPHONE = "microphone"

    private class MediaTile(val key: String, val icon: TileIcon, val title: String, val path: String)

    private val media = listOf(
        MediaTile("media:play", TileIcon.PLAY_PAUSE, Texts.get("pc_models.play_pause"), "/api/audio/media/play-pause"),
        MediaTile("media:previous", TileIcon.PREVIOUS, Texts.get("pc_models.previous"), "/api/audio/media/previous"),
        MediaTile("media:next", TileIcon.NEXT, Texts.get("pc_models.next"), "/api/audio/media/next"),
        MediaTile("media:stop", TileIcon.STOP, Texts.get("pc_models.stop"), "/api/audio/media/stop"),
    )

    fun build(state: PcState, busyKeys: Set<String>, live: Boolean): List<DeckTile> {
        val tiles = ArrayList<DeckTile>()
        fun add(key: String, icon: TileIcon, title: String, status: String, tone: TileTone, enabled: Boolean = true) {
            val busy = key in busyKeys
            tiles.add(DeckTile(key, icon, title, status, tone, enabled && live && !busy, busy))
        }

        when (state.output?.muted) {
            null -> add(KEY_OUTPUT, TileIcon.VOLUME_OFF, Texts.get("pc_models.sound"), Texts.get("pc_models.no_output_device"), TileTone.NORMAL, enabled = false)
            true -> add(KEY_OUTPUT, TileIcon.VOLUME_OFF, Texts.get("pc_models.sound"), Texts.get("pc_models.muted"), TileTone.WARNING)
            false -> add(KEY_OUTPUT, TileIcon.VOLUME, Texts.get("pc_models.sound"), Texts.get("pc_models.on"), TileTone.NORMAL)
        }
        when (state.microphoneMuted) {
            null ->
                add(KEY_MICROPHONE, TileIcon.MICROPHONE_OFF, Texts.get("pc_models.microphone"), Texts.get("pc_models.no_microphone"), TileTone.NORMAL, enabled = false)
            true -> add(KEY_MICROPHONE, TileIcon.MICROPHONE_OFF, Texts.get("pc_models.microphone"), Texts.get("pc_models.muted"), TileTone.WARNING)
            false -> add(KEY_MICROPHONE, TileIcon.MICROPHONE, Texts.get("pc_models.microphone"), Texts.get("pc_models.on"), TileTone.NORMAL)
        }
        for (item in media) add(item.key, item.icon, item.title, Texts.get("pc_models.media"), TileTone.NORMAL)
        add(KEY_SEND, TileIcon.SEND, Texts.get("pc_models.send_to_pc"), Texts.get("pc_models.link_or_text"), TileTone.NORMAL)
        add(KEY_UPDATES, TileIcon.UPDATES, Texts.get("pc_models.app_updates"), "winget", TileTone.NORMAL)
        for (action in enumValues<PowerAction>()) {
            val pending = state.pendingPower?.action == action
            // Locking is harmless and stays available while something else is pending.
            val enabled = state.pendingPower == null || action == PowerAction.LOCK
            val icon = when (action) {
                PowerAction.LOCK -> TileIcon.LOCK
                PowerAction.SLEEP -> TileIcon.SLEEP
                PowerAction.RESTART -> TileIcon.RESTART
                PowerAction.SHUT_DOWN -> TileIcon.POWER
            }
            add(
                powerKey(action),
                icon,
                action.title,
                if (pending) Texts.get("pc_models.pending") else "PC",
                if (pending) TileTone.WARNING else TileTone.NORMAL,
                enabled,
            )
        }
        return tiles
    }

    fun command(state: PcState, key: String): DeckCommand? {
        when (key) {
            KEY_OUTPUT -> return state.output?.let {
                DeckCommand(key, if (it.muted) "/api/audio/unmute" else "/api/audio/mute", null)
            }
            KEY_MICROPHONE -> return state.microphoneMuted?.let {
                DeckCommand(key, if (it) "/api/audio/microphone/unmute" else "/api/audio/microphone/mute", null)
            }
        }
        media.firstOrNull { it.key == key }?.let { return DeckCommand(key, it.path, null) }
        val action = enumValues<PowerAction>().firstOrNull { powerKey(it) == key } ?: return null
        if (state.pendingPower != null && action != PowerAction.LOCK) return null
        return DeckCommand(key, "/api/power/${action.wireName}", confirmation(action))
    }

    /** Text of the banner, or null when nothing is pending and nothing failed. */
    fun notice(state: PcState): String? {
        val pending = state.pendingPower
        if (pending != null) {
            val verb = when (pending.action) {
                PowerAction.LOCK -> Texts.get("pc_models.locks")
                PowerAction.SLEEP -> Texts.get("pc_models.goes_to_sleep")
                PowerAction.RESTART -> Texts.get("pc_models.restarts")
                PowerAction.SHUT_DOWN -> Texts.get("pc_models.shuts_down")
            }
            return Texts.get("pc_models.the_pc_in_s", verb, pending.secondsRemaining)
        }
        val failure = state.powerFailure ?: return null
        return Texts.get("pc_models.did_not_happen", failure.action.title, ErrorMapper.codeMessage(failure.errorCode))
    }

    private fun powerKey(action: PowerAction): String = "power:${action.wireName}"

    private fun confirmation(action: PowerAction): Confirmation = when (action) {
        PowerAction.LOCK -> Confirmation(Texts.get("pc_models.lock_the_pc"), Texts.get("pc_models.you_need_your_pin_or_password"), Texts.get("pc_models.lock"))
        PowerAction.SLEEP -> Confirmation(
            Texts.get("pc_models.put_the_pc_to_sleep"),
            Texts.get("pc_models.deckhand_cannot_reach_the_pc_until"),
            Texts.get("pc_models.sleep"),
        )
        PowerAction.RESTART -> Confirmation(
            Texts.get("pc_models.restart_the_pc"),
            Texts.get("pc_models.it_restarts_after_30_seconds_until"),
            Texts.get("pc_models.restart"),
        )
        PowerAction.SHUT_DOWN -> Confirmation(
            Texts.get("pc_models.shut_down_the_pc"),
            Texts.get("pc_models.it_shuts_down_after_30_seconds"),
            Texts.get("pc_models.shut_down"),
        )
    }
}

object ShareLogic {
    /** Same limits as the PC. */
    const val MAX_TEXT_LENGTH = 4000
    private const val MAX_LINK_LENGTH = 2048
    private val linkPattern = Regex("https?://[^\\s<>\"]+", RegexOption.IGNORE_CASE)

    /** The first http(s) link in the text; apps often share a title together with the link. */
    fun findLink(text: String): String? {
        val candidate = linkPattern.find(text)?.value?.trimEnd('.', ',', ';', '!', '?', ')', ']', '\'') ?: return null
        val host = candidate.substringAfter("://").substringBefore('/').substringBefore('?').substringBefore('#')
        // Credentials in a link mostly disguise the real host; the PC refuses them too.
        return candidate.takeIf { host.isNotEmpty() && '@' !in host && it.length <= MAX_LINK_LENGTH }
    }

    fun canCopy(text: String): Boolean = text.isNotEmpty() && text.length <= MAX_TEXT_LENGTH

    fun linkBody(link: String): String = JSONObject().put("url", link).toString()

    fun textBody(text: String): String = JSONObject().put("text", text).toString()
}
