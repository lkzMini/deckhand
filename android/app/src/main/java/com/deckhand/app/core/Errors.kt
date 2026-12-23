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
}

enum class ErrorContext {
    PAIR,
    LIST,
    ACTION,
}

object ErrorMapper {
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
                "The pairing code is wrong, expired, or no longer valid. In the PC tray, create a new code and try again."
            statusCode == 401 ->
                "This device's token is missing, invalid, or revoked. Pair again."
            statusCode == 403 && code == "force_close_not_allowed" ->
                "Force close is not allowed for this app."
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
            statusCode == 500 && code == "launch_failed" ->
                "The PC could not launch that app."
            statusCode == 500 && code == "close_failed" ->
                "The PC could not close that app."
            statusCode == 500 && code == "force_close_failed" ->
                "The PC could not force close that app."
            statusCode in 500..599 ->
                "The PC agent could not complete the request. Check the PC's tray app and try again."
            else ->
                "The PC returned an unexpected response (HTTP $statusCode). Make sure the address and port belong to the Deckhand agent."
        }
    }

    fun invalidResponseMessage(): String =
        "The PC sent an unexpected response. Make sure the address and port belong to the Deckhand agent."
}
