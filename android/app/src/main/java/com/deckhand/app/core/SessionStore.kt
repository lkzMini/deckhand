package com.deckhand.app.core

data class EncryptedToken(val iv: ByteArray, val ciphertext: ByteArray)

/** Encrypts the device token with a key held by the Android Keystore. */
interface TokenCipher {
    fun encrypt(plaintext: String): EncryptedToken?
    fun decrypt(iv: ByteArray, ciphertext: ByteArray): String?
    fun deleteKey(): Boolean
}

/** Minimal storage abstraction so SessionStore is testable without Android. */
interface KeyValueStore {
    fun getString(key: String): String?
    fun putStrings(values: Map<String, String?>): Boolean
    fun clear(): Boolean
}

data class StoredSession(
    val address: ServerAddress,
    val pinFingerprint: String,
    val token: String,
    val deviceId: String,
    val deviceName: String,
)

/**
 * Stores the pinned fingerprint and address alongside a Keystore-encrypted device token.
 * The plaintext token is never written to storage and never saved in saved instance state.
 */
class SessionStore(
    private val storage: KeyValueStore,
    private val tokenCipher: TokenCipher,
) {
    fun load(): StoredSession? {
        val host = storage.getString(KEY_HOST) ?: return null
        val portText = storage.getString(KEY_PORT) ?: return invalidate()
        val pin = Fingerprint.normalize(storage.getString(KEY_PIN) ?: return invalidate()) ?: return invalidate()
        val ivText = storage.getString(KEY_TOKEN_IV) ?: return invalidate()
        val cipherText = storage.getString(KEY_TOKEN_CIPHERTEXT) ?: return invalidate()
        val deviceId = storage.getString(KEY_DEVICE_ID)?.takeIf { it.isNotBlank() } ?: return invalidate()
        val deviceName = storage.getString(KEY_DEVICE_NAME)?.takeIf { it.isNotBlank() } ?: return invalidate()

        val address = when (val parsed = ServerAddressParser.parse(host, portText)) {
            is AddressValidation.Valid -> parsed.address
            is AddressValidation.Invalid -> return invalidate()
        }
        val iv = Hex.decodeOrNull(ivText) ?: return invalidate()
        val encrypted = Hex.decodeOrNull(cipherText) ?: return invalidate()
        val token = tokenCipher.decrypt(iv, encrypted)?.takeIf { it.isNotBlank() } ?: return invalidate()
        return StoredSession(address, pin, token, deviceId, deviceName)
    }

    fun save(session: StoredSession): Boolean {
        val pin = Fingerprint.normalize(session.pinFingerprint) ?: return false
        if (!isValidSession(session)) return false
        val encrypted = tokenCipher.encrypt(session.token) ?: return false
        return storage.putStrings(
            mapOf(
                KEY_HOST to session.address.host,
                KEY_PORT to session.address.port.toString(),
                KEY_PIN to pin,
                KEY_TOKEN_IV to Hex.encode(encrypted.iv),
                KEY_TOKEN_CIPHERTEXT to Hex.encode(encrypted.ciphertext),
                KEY_DEVICE_ID to session.deviceId,
                KEY_DEVICE_NAME to session.deviceName,
            ),
        )
    }

    /** Changes only the PC address; the token, certificate pin and device identity stay untouched. */
    fun updateAddress(address: ServerAddress): Boolean {
        if (storage.getString(KEY_HOST) == null) return false
        return storage.putStrings(
            mapOf(
                KEY_HOST to address.host,
                KEY_PORT to address.port.toString(),
            ),
        )
    }

    fun clear(): Boolean {
        val storageCleared = storage.clear()
        val keyDeleted = tokenCipher.deleteKey()
        return storageCleared && keyDeleted
    }

    private fun invalidate(): StoredSession? {
        clear()
        return null
    }

    private fun isValidSession(session: StoredSession): Boolean =
        session.token.isNotBlank() &&
            session.deviceId.isNotBlank() &&
            session.deviceName.isNotBlank() &&
            session.address.port in 1..65535 &&
            session.address.host.isNotBlank()

    companion object {
        const val KEY_HOST = "host"
        const val KEY_PORT = "port"
        const val KEY_PIN = "pin_sha256"
        const val KEY_TOKEN_IV = "token_iv"
        const val KEY_TOKEN_CIPHERTEXT = "token_ciphertext"
        const val KEY_DEVICE_ID = "device_id"
        const val KEY_DEVICE_NAME = "device_name"
    }
}
