package com.deckhand.app.core

import org.json.JSONObject

enum class AppAction(val pathSegment: String) {
    LAUNCH("launch"),
    CLOSE("close"),
    FORCE_CLOSE("force-close"),
}

data class AppItem(
    val id: String,
    val name: String,
    val running: Boolean,
    val closeBehavior: String,
    val forceCloseAllowed: Boolean,
    /** "app", "obs" (shown on the OBS tab only) or "action" (opens something; nothing to close). */
    val kind: String = KIND_APP,
    /** Changes when the icon does; null when the PC has none. */
    val iconVersion: String? = null,
) {
    val launchOnly: Boolean
        get() = kind == KIND_ACTION

    companion object {
        const val KIND_APP = "app"
        const val KIND_OBS = "obs"
        const val KIND_ACTION = "action"
    }
}

data class PairResult(
    val token: String,
    val deviceId: String,
    val deviceName: String,
)

data class ActionResult(
    val id: String,
    val running: Boolean,
    val outcome: String,
)

data class ApiErrorBody(
    val error: String?,
    val message: String?,
    val retryAfterSeconds: Int?,
)

object ApiCodec {
    private val launchOutcomes = setOf("started", "broughtToFront", "alreadyRunning")
    private val closeOutcomes = setOf("closed", "runningInTray", "stillRunning", "alreadyStopped")
    private val forceCloseOutcomes = setOf("forceClosed", "alreadyStopped")
    private val tokenPattern = Regex("[A-Za-z0-9_-]{16,512}")

    fun encodePairRequest(code: String, deviceName: String): String =
        JSONObject()
            .put("code", code)
            .put("deviceName", deviceName)
            .toString()

    fun parsePairResponse(body: String): PairResult? {
        val root = Json.parseObjectOrNull(body) ?: return null
        val token = root.requiredNonBlankString("token") ?: return null
        if (!tokenPattern.matches(token)) return null
        val deviceId = root.requiredNonBlankString("deviceId") ?: return null
        val deviceName = root.requiredNonBlankString("deviceName") ?: return null
        return PairResult(token, deviceId, deviceName)
    }

    fun parseApps(body: String): List<AppItem>? {
        val root = Json.parseObjectOrNull(body) ?: return null
        val array = root.optJSONArray("apps") ?: return null
        val seen = HashSet<String>()
        val result = ArrayList<AppItem>(array.length())
        for (i in 0 until array.length()) {
            val item = array.optJSONObject(i) ?: return null
            val id = item.requiredNonBlankString("id") ?: return null
            val name = item.requiredNonBlankString("name") ?: return null
            val running = item.requiredBoolean("running") ?: return null
            val closeBehavior = item.requiredNonBlankString("closeBehavior") ?: return null
            val forceCloseAllowed = item.requiredBoolean("forceCloseAllowed") ?: return null
            if (!seen.add(id)) return null
            val kind = item.optionalString("kind") ?: AppItem.KIND_APP
            result.add(AppItem(id, name, running, closeBehavior, forceCloseAllowed, kind, item.optionalString("iconVersion")))
        }
        return result
    }

    fun parseActionResult(
        body: String,
        expectedId: String,
        action: AppAction,
        launchOnly: Boolean = false,
    ): ActionResult? {
        val root = Json.parseObjectOrNull(body) ?: return null
        val id = root.requiredNonBlankString("id") ?: return null
        if (id != expectedId) return null
        val running = root.requiredBoolean("running") ?: return null
        val outcome = root.requiredNonBlankString("outcome") ?: return null
        val allowed = when (action) {
            AppAction.LAUNCH -> launchOutcomes
            AppAction.CLOSE -> closeOutcomes
            AppAction.FORCE_CLOSE -> forceCloseOutcomes
        }
        if (outcome !in allowed) return null
        val expectedRunning = when (action) {
            // Actions open something and are never tracked as running.
            AppAction.LAUNCH -> !launchOnly
            AppAction.CLOSE -> outcome == "runningInTray" || outcome == "stillRunning"
            AppAction.FORCE_CLOSE -> false
        }
        if (running != expectedRunning) return null
        return ActionResult(id, running, outcome)
    }

    fun parseError(body: String): ApiErrorBody? {
        val root = Json.parseObjectOrNull(body) ?: return null
        val error = root.optionalString("error")
        val message = root.optionalString("message")
        val retry = when (val value = root.opt("retryAfterSeconds")) {
            is Number -> value.toInt().takeIf { it >= 0 }
            else -> null
        }
        return ApiErrorBody(error, message, retry)
    }

    fun actionPath(appId: String, action: AppAction): String =
        "/api/apps/${pathSegment(appId)}/${action.pathSegment}"

    /** Body of actions the user has just confirmed in a dialog. */
    fun confirmedBody(): String = JSONObject().put("confirm", true).toString()

    fun pathSegment(value: String): String {
        val bytes = value.toByteArray(Charsets.UTF_8)
        val result = StringBuilder(bytes.size)
        for (byte in bytes) {
            val valueByte = byte.toInt() and 0xFF
            val isUnreserved = (valueByte in 'a'.code..'z'.code) ||
                (valueByte in 'A'.code..'Z'.code) ||
                (valueByte in '0'.code..'9'.code) ||
                valueByte == '-'.code || valueByte == '.'.code ||
                valueByte == '_'.code || valueByte == '~'.code
            if (isUnreserved) {
                result.append(valueByte.toChar())
            } else {
                result.append('%')
                result.append(Hex.encode(byteArrayOf(byte)))
            }
        }
        return result.toString()
    }
}
