package com.deckhand.app.core

sealed class PairingState {
    data object Idle : PairingState()
    data class Observing(val address: ServerAddress) : PairingState()
    data class AwaitingConfirmation(
        val address: ServerAddress,
        val deviceName: String,
        val fingerprint: String,
    ) : PairingState()

    data class Pairing(
        val address: ServerAddress,
        val deviceName: String,
        val fingerprint: String,
    ) : PairingState()

    data class Paired(val session: StoredSession) : PairingState()
}

data class PendingPairing(
    val address: ServerAddress,
    val code: String,
    val deviceName: String,
    val fingerprint: String,
)

sealed class PairOutcome {
    data class Success(val session: StoredSession) : PairOutcome()
    data class Failure(val message: String) : PairOutcome()
    data object Ignored : PairOutcome()
}

object PairingInput {
    private const val CODE_LENGTH = 8
    private const val CODE_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"

    fun normalizeCode(raw: String?): String? {
        if (raw == null) return null
        val builder = StringBuilder(CODE_LENGTH)
        for (char in raw) {
            if (char == '-' || char.isWhitespace()) continue
            if (builder.length >= CODE_LENGTH) return null
            val upper = when (char) {
                in 'a'..'z' -> char - ('a' - 'A')
                else -> char
            }
            if (upper !in CODE_ALPHABET) return null
            builder.append(upper)
        }
        return if (builder.length == CODE_LENGTH) builder.toString() else null
    }

    fun normalizeDeviceName(raw: String?): String? {
        val trimmed = raw?.trim() ?: return null
        if (trimmed.length !in 1..64) return null
        if (trimmed.any { it.code < 0x20 || it.code in 0x7F..0x9F }) return null
        return trimmed
    }

    fun formatCodeForDisplay(code: String): String =
        if (code.length == CODE_LENGTH) "${code.substring(0, 4)}-${code.substring(4)}" else code
}

/**
 * Pairing state machine. It never sends anything during observation or before the user
 * confirms the displayed fingerprint. All methods are intended to be called on the main thread.
 */
class PairingCoordinator(private val sessionStore: SessionStore) {
    var state: PairingState = PairingState.Idle
        private set

    private data class PendingInput(
        val address: ServerAddress,
        val code: String,
        val deviceName: String,
        val fingerprint: String? = null,
    )

    private var pending: PendingInput? = null

    fun beginObservation(address: ServerAddress, rawCode: String?, rawDeviceName: String?): String? {
        if (state !is PairingState.Idle) {
            return "A pairing step is already in progress."
        }
        val code = PairingInput.normalizeCode(rawCode)
            ?: return "Enter the 8-character one-time code from the PC tray (for example ABCD-EFGH)."
        val deviceName = PairingInput.normalizeDeviceName(rawDeviceName)
            ?: return "Device name must be 1 to 64 characters with no control characters."
        pending = PendingInput(address, code, deviceName)
        state = PairingState.Observing(address)
        return null
    }

    /** Stores the observed fingerprint and waits for explicit user confirmation. */
    fun observationSucceeded(fingerprint: String): Boolean {
        if (state !is PairingState.Observing) return false
        val current = pending ?: return false
        val normalized = Fingerprint.normalize(fingerprint) ?: return false
        pending = current.copy(fingerprint = normalized)
        state = PairingState.AwaitingConfirmation(current.address, current.deviceName, normalized)
        return true
    }

    fun observationFailed() {
        if (state is PairingState.Observing) {
            pending = null
            state = PairingState.Idle
        }
    }

    /** Cancels observation or confirmation. Never cancels or duplicates an in-flight pairing request. */
    fun cancel(): Boolean {
        return when (state) {
            is PairingState.Observing, is PairingState.AwaitingConfirmation -> {
                pending = null
                state = PairingState.Idle
                true
            }
            else -> false
        }
    }

    /**
     * Transitions to the pinned request exactly once. A second call returns null so rotation or
     * repeated taps cannot send the code twice.
     */
    fun beginPairing(): PendingPairing? {
        val awaiting = state as? PairingState.AwaitingConfirmation ?: return null
        val current = pending ?: return null
        if (current.fingerprint != awaiting.fingerprint ||
            current.address != awaiting.address ||
            current.deviceName != awaiting.deviceName
        ) {
            pending = null
            state = PairingState.Idle
            return null
        }
        state = PairingState.Pairing(awaiting.address, awaiting.deviceName, awaiting.fingerprint)
        return PendingPairing(current.address, current.code, current.deviceName, awaiting.fingerprint)
    }

    /** Applies the pinned pairing response and persists the session only after a valid 200. */
    fun completePairing(result: TransportResult): PairOutcome {
        val pairing = state as? PairingState.Pairing ?: return PairOutcome.Ignored
        return when (result) {
            is TransportResult.Failure ->
                fail(ErrorMapper.networkMessage(result.kind, pairing.address))
            is TransportResult.HttpResponse -> {
                if (result.statusCode != 200) {
                    fail(
                        ErrorMapper.httpMessage(
                            result.statusCode,
                            result.body,
                            ErrorContext.PAIR,
                            result.retryAfterHeaderSeconds,
                        ),
                    )
                } else {
                    val response = ApiCodec.parsePairResponse(result.body)
                    if (response == null) {
                        fail(ErrorMapper.invalidResponseMessage())
                    } else {
                        val session = StoredSession(
                            address = pairing.address,
                            pinFingerprint = pairing.fingerprint,
                            token = response.token,
                            deviceId = response.deviceId,
                            deviceName = response.deviceName,
                        )
                        if (!sessionStore.save(session)) {
                            fail("The pairing response could not be stored securely on this device. Check storage and pair again.")
                        } else {
                            pending = null
                            state = PairingState.Paired(session)
                            PairOutcome.Success(session)
                        }
                    }
                }
            }
        }
    }

    /** Called when entering a fresh pairing flow after a previous successful pairing. */
    fun resetPairedState(): Boolean {
        if (state is PairingState.Paired) {
            pending = null
            state = PairingState.Idle
            return true
        }
        return false
    }

    private fun fail(message: String): PairOutcome.Failure {
        pending = null
        state = PairingState.Idle
        return PairOutcome.Failure(message)
    }
}
