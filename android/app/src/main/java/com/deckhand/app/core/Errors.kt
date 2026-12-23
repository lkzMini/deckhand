package com.deckhand.app.core

enum class NetworkFailureKind {
    UNKNOWN_HOST,
    CONNECTION_REFUSED,
    TIMEOUT,
    NO_ROUTE,
    PIN_MISMATCH,
    TLS_ERROR,
    INVALID_RESPONSE,
    NETWORK_ERROR,
}

data class TransportRequest(
    val method: String,
    val path: String,
    val body: String? = null,
    val bearerToken: String? = null,
)

sealed class ObserveResult {
    data class Certificate(val fingerprint: String) : ObserveResult()
    data class Failure(val kind: NetworkFailureKind) : ObserveResult()
}

sealed class TransportResult {
    data class HttpResponse(
        val statusCode: Int,
        val body: String,
        val retryAfterHeaderSeconds: Int? = null,
        /** The raw body of an image response; [body] is then empty. */
        val image: ByteArray? = null,
    ) : TransportResult()

    data class Failure(val kind: NetworkFailureKind) : TransportResult()
}

/** All HTTPS work goes through this interface so protocol and pair policy stay JVM-testable. */
interface DeckhandTransport {
    /** Opens a TLS connection, reads the leaf certificate, and closes it without writing HTTP bytes. */
    fun observeCertificate(address: ServerAddress, timeoutMs: Int): ObserveResult

    /** Performs one HTTPS request only if the peer leaf certificate matches the pinned fingerprint. */
    fun request(
        address: ServerAddress,
        pinnedFingerprint: String,
        request: TransportRequest,
        timeoutMs: Int,
    ): TransportResult

    /** Closes a kept-alive connection, if any. */
    fun disconnect() = Unit
}

enum class ErrorContext {
    PAIR,
    LIST,
    ACTION,
}

object ErrorMapper {
    /** Fixed texts for known error codes; server-provided messages are never shown. */
    private val commandMessages = mapOf(
        "confirmation_required" to "The PC needs a confirmation for this action. Try again.",
        "obs_streaming" to "OBS is streaming. Stop the stream first.",
        "obs_recording" to "OBS is recording. Stop the recording first.",
        "obs_replay_buffer_active" to
            "The OBS replay buffer is active and may hold unsaved footage. Stop it in OBS on the PC first.",
        "obs_virtual_camera_active" to "The OBS virtual camera is in use. Stop it in OBS on the PC first.",
        "obs_state_unverified" to
            "OBS is running but the PC cannot check whether it is recording or streaming, so nothing was done.",
        "obs_not_running" to "OBS is not running.",
        "obs_password_required" to
            "OBS needs its WebSocket password. Enter it on the PC: Deckhand, Settings.",
        "obs_authentication_failed" to
            "OBS rejected the saved password. Update it on the PC: Deckhand, Settings.",
        "obs_unavailable" to "OBS did not answer. Check that its WebSocket server is enabled.",
        "obs_scene_not_found" to "That scene is no longer in OBS.",
        "obs_input_not_found" to "That audio input is no longer in OBS.",
        "obs_not_recording" to "OBS is not recording.",
        "obs_request_failed" to "OBS refused the request. Check OBS on the PC.",
        "stream_mode_not_configured" to "Set up stream mode on the PC first: Deckhand, OBS deck.",
        "stream_mode_no_obs" to "OBS is not in the PC's allowlist, so stream mode cannot start it.",
        "launch_failed" to "The PC could not launch that app.",
        "power_action_pending" to "Another power action is already pending.",
        "power_failed" to "Windows refused it.",
        "upgrade_running" to "An app update is still running on the PC. Wait until it finishes.",
        "nothing_to_cancel" to "There is nothing left to cancel.",
        "audio_device_missing" to "The PC has no such audio device.",
        "audio_failed" to "Windows could not change the audio.",
        "invalid_link" to "Only complete http and https links can be opened.",
        "invalid_text" to "The text is empty or too long.",
        "share_failed" to "Windows could not complete it. Try again.",
        "winget_busy" to "The PC is already working on updates.",
        "winget_selection_invalid" to "The list of updates changed. Check for updates again.",
        "confirm_all_required" to "Updating everything needs a second confirmation.",
        "winget_unavailable" to "winget could not be started on the PC.",
        "winget_failed" to "winget could not list the updates.",
        "obs_running" to "Close OBS first.",
        "app_in_use" to "The app is in use. Close it on the PC and try again.",
        "installer_busy" to "Another installation is running on the PC.",
        "restart_first" to "Restart the PC and try again.",
        "disk_full" to "The PC has no free space.",
        "declined_on_pc" to "It was cancelled on the PC.",
        "download_failed" to "The download failed.",
        "hash_mismatch" to "The download did not match its published hash, so it was not installed.",
        "not_applicable" to "winget found no matching update for this app.",
        "install_failed" to "The installer failed or was cancelled on the PC.",
        "obs_result_unknown" to "The connection to OBS was lost. Check its state before trying again.",
    )

    /** Text for an error code inside a state response, such as one failed update out of several. */
    fun codeMessage(code: String?): String = commandMessages[code] ?: "The PC could not complete it."

    fun networkMessage(kind: NetworkFailureKind, address: ServerAddress): String = when (kind) {
        NetworkFailureKind.UNKNOWN_HOST ->
            "Cannot find the PC at ${address.host}. Check the IP address and Wi-Fi."
        NetworkFailureKind.CONNECTION_REFUSED ->
            "The PC refused the connection on port ${address.port}. Make sure the Deckhand agent is running and listening on that port."
        NetworkFailureKind.TIMEOUT ->
            "The PC did not respond. Check that it is on, on the same Wi-Fi, and reachable at ${address.baseUrl}."
        NetworkFailureKind.NO_ROUTE ->
            "No network route to the PC. Check Wi-Fi and the PC's IP address."
        NetworkFailureKind.PIN_MISMATCH ->
            "The PC presented a different certificate than the pinned one. Nothing was sent. If the PC's certificate was replaced, pair again."
        NetworkFailureKind.TLS_ERROR ->
            "Could not establish a secure connection to the PC. Check that the address and port belong to the Deckhand agent."
        NetworkFailureKind.INVALID_RESPONSE ->
            "The PC sent an unexpected response. Make sure the address and port belong to the Deckhand agent."
        NetworkFailureKind.NETWORK_ERROR ->
            "Network error while contacting the PC. Check Wi-Fi and try again."
    }

    fun httpMessage(
        statusCode: Int,
        body: String,
        context: ErrorContext,
        retryAfterHeaderSeconds: Int? = null,
    ): String {
        val error = ApiCodec.parseError(body)
        val code = error?.error
        return when {
            statusCode == 400 && code == "invalid_device_name" ->
                "Device name must be 1 to 64 characters with no control characters."
            statusCode == 401 && (context == ErrorContext.PAIR || code == "invalid_code") ->
                "The pairing code is wrong, expired, or no longer valid. In Deckhand on the PC, create a new code and try again."
            statusCode == 401 ->
                "This device's token is missing, invalid, or revoked. Pair again."
            statusCode == 403 && code == "force_close_not_allowed" ->
                "Force close is not allowed for this app."
            code != null && commandMessages.containsKey(code) -> commandMessages.getValue(code)
            statusCode == 403 ->
                "The PC refused this request."
            statusCode == 404 && code == "app_not_found" ->
                "That app is not in the PC's allowlist. Refresh the app list."
            statusCode == 404 ->
                "The PC did not recognize that request. Check the address and port belong to the Deckhand agent."
            statusCode == 429 -> {
                val seconds = error?.retryAfterSeconds ?: retryAfterHeaderSeconds
                if (seconds != null) {
                    "Too many attempts. Wait $seconds seconds and try again."
                } else {
                    "Too many attempts. Wait a minute and try again."
                }
            }
            statusCode == 500 && code == "close_failed" ->
                "The PC could not close that app."
            statusCode == 500 && code == "force_close_failed" ->
                "The PC could not force close that app."
            statusCode in 500..599 ->
                "The PC agent could not complete the request. Check Deckhand on the PC and try again."
            else ->
                "The PC returned an unexpected response (HTTP $statusCode). Make sure the address and port belong to the Deckhand agent."
        }
    }

    fun invalidResponseMessage(): String =
        "The PC sent an unexpected response. Make sure the address and port belong to the Deckhand agent."
}
