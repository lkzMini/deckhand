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
        "confirmation_required" to Texts.get("errors.the_pc_needs_a_confirmation_for"),
        "obs_streaming" to Texts.get("errors.obs_is_streaming_stop_the_stream"),
        "obs_recording" to Texts.get("errors.obs_is_recording_stop_the_recording"),
        "obs_replay_buffer_active" to
            Texts.get("errors.the_obs_replay_buffer_is_active"),
        "obs_virtual_camera_active" to Texts.get("errors.the_obs_virtual_camera_is_in"),
        "obs_state_unverified" to
            Texts.get("errors.obs_is_running_but_the_pc"),
        "obs_not_running" to Texts.get("errors.obs_is_not_running"),
        "obs_password_required" to
            Texts.get("errors.obs_needs_its_websocket_password_enter"),
        "obs_authentication_failed" to
            Texts.get("errors.obs_rejected_the_saved_password_update"),
        "obs_unavailable" to Texts.get("errors.obs_did_not_answer_check_that"),
        "obs_scene_not_found" to Texts.get("errors.that_scene_is_no_longer_in"),
        "obs_input_not_found" to Texts.get("errors.that_audio_input_is_no_longer"),
        "obs_not_recording" to Texts.get("errors.obs_is_not_recording"),
        "obs_request_failed" to Texts.get("errors.obs_refused_the_request_check_obs"),
        "stream_mode_not_configured" to Texts.get("errors.set_up_stream_mode_on_the"),
        "stream_mode_no_obs" to Texts.get("errors.obs_is_not_in_the_pc"),
        "launch_failed" to Texts.get("errors.the_pc_could_not_launch_that"),
        "power_action_pending" to Texts.get("errors.another_power_action_is_already_pending"),
        "power_failed" to Texts.get("errors.windows_refused_it"),
        "upgrade_running" to Texts.get("errors.an_app_update_is_still_running"),
        "nothing_to_cancel" to Texts.get("errors.there_is_nothing_left_to_cancel"),
        "audio_device_missing" to Texts.get("errors.the_pc_has_no_such_audio"),
        "audio_failed" to Texts.get("errors.windows_could_not_change_the_audio"),
        "invalid_link" to Texts.get("errors.only_complete_http_and_https_links"),
        "invalid_text" to Texts.get("errors.the_text_is_empty_or_too"),
        "share_failed" to Texts.get("errors.windows_could_not_complete_it_try"),
        "winget_busy" to Texts.get("errors.the_pc_is_already_working_on"),
        "winget_selection_invalid" to Texts.get("errors.the_list_of_updates_changed_check"),
        "confirm_all_required" to Texts.get("errors.updating_everything_needs_a_second_confirmation"),
        "winget_unavailable" to Texts.get("errors.winget_could_not_be_started_on"),
        "winget_failed" to Texts.get("errors.winget_could_not_list_the_updates"),
        "obs_running" to Texts.get("errors.close_obs_first"),
        "app_in_use" to Texts.get("errors.the_app_is_in_use_close"),
        "installer_busy" to Texts.get("errors.another_installation_is_running_on_the"),
        "restart_first" to Texts.get("errors.restart_the_pc_and_try_again"),
        "disk_full" to Texts.get("errors.the_pc_has_no_free_space"),
        "declined_on_pc" to Texts.get("errors.it_was_cancelled_on_the_pc"),
        "download_failed" to Texts.get("errors.the_download_failed"),
        "hash_mismatch" to Texts.get("errors.the_download_did_not_match_its"),
        "not_applicable" to Texts.get("errors.winget_found_no_matching_update_for"),
        "install_failed" to Texts.get("errors.the_installer_failed_or_was_cancelled"),
        "obs_result_unknown" to Texts.get("errors.the_connection_to_obs_was_lost"),
    )

    /** Text for an error code inside a state response, such as one failed update out of several. */
    fun codeMessage(code: String?): String = commandMessages[code] ?: Texts.get("errors.the_pc_could_not_complete_it")

    fun networkMessage(kind: NetworkFailureKind, address: ServerAddress): String = when (kind) {
        NetworkFailureKind.UNKNOWN_HOST ->
            Texts.get("errors.cannot_find_the_pc_at_check", address.host)
        NetworkFailureKind.CONNECTION_REFUSED ->
            Texts.get("errors.the_pc_refused_the_connection_on", address.port)
        NetworkFailureKind.TIMEOUT ->
            Texts.get("errors.the_pc_did_not_respond_check", address.baseUrl)
        NetworkFailureKind.NO_ROUTE ->
            Texts.get("errors.no_network_route_to_the_pc")
        NetworkFailureKind.PIN_MISMATCH ->
            Texts.get("errors.the_pc_presented_a_different_certificate")
        NetworkFailureKind.TLS_ERROR ->
            Texts.get("errors.could_not_establish_a_secure_connection")
        NetworkFailureKind.INVALID_RESPONSE ->
            Texts.get("errors.the_pc_sent_an_unexpected_response")
        NetworkFailureKind.NETWORK_ERROR ->
            Texts.get("errors.network_error_while_contacting_the_pc")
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
                Texts.get("errors.device_name_must_be_1_to")
            statusCode == 401 && (context == ErrorContext.PAIR || code == "invalid_code") ->
                Texts.get("errors.the_pairing_code_is_wrong_expired")
            statusCode == 401 ->
                Texts.get("errors.this_device_s_token_is_missing")
            statusCode == 403 && code == "force_close_not_allowed" ->
                Texts.get("errors.force_close_is_not_allowed_for")
            code != null && commandMessages.containsKey(code) -> commandMessages.getValue(code)
            statusCode == 403 ->
                Texts.get("errors.the_pc_refused_this_request")
            statusCode == 404 && code == "app_not_found" ->
                Texts.get("errors.that_app_is_not_in_the")
            statusCode == 404 ->
                Texts.get("errors.the_pc_did_not_recognize_that")
            statusCode == 429 -> {
                val seconds = error?.retryAfterSeconds ?: retryAfterHeaderSeconds
                if (seconds != null) {
                    Texts.get("errors.too_many_attempts_wait_seconds_and", seconds)
                } else {
                    Texts.get("errors.too_many_attempts_wait_a_minute")
                }
            }
            statusCode == 500 && code == "close_failed" ->
                Texts.get("errors.the_pc_could_not_close_that")
            statusCode == 500 && code == "force_close_failed" ->
                Texts.get("errors.the_pc_could_not_force_close")
            statusCode in 500..599 ->
                Texts.get("errors.the_pc_agent_could_not_complete")
            else ->
                Texts.get("errors.the_pc_returned_an_unexpected_response", statusCode)
        }
    }

    fun invalidResponseMessage(): String =
        Texts.get("errors.the_pc_sent_an_unexpected_response")
}
