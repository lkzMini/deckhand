package com.deckhand.app.core

class FakeKeyValueStore(initial: Map<String, String> = emptyMap()) : KeyValueStore {
    val values = initial.toMutableMap()
    var putResult = true
    var clearResult = true
    var lastPut: Map<String, String?>? = null

    override fun getString(key: String): String? = values[key]

    override fun putStrings(values: Map<String, String?>): Boolean {
        lastPut = values
        if (!putResult) return false
        for ((key, value) in values) {
            if (value == null) this.values.remove(key) else this.values[key] = value
        }
        return true
    }

    override fun clear(): Boolean {
        if (!clearResult) return false
        values.clear()
        return true
    }
}

class FakeTokenCipher : TokenCipher {
    var encryptFails = false
    var decryptFails = false
    var encryptCalls = 0
    var decryptCalls = 0
    var keyDeleteCalls = 0

    override fun encrypt(plaintext: String): EncryptedToken? {
        encryptCalls++
        if (encryptFails) return null
        return EncryptedToken(
            iv = IV,
            ciphertext = xor(plaintext.toByteArray(Charsets.UTF_8)),
        )
    }

    override fun decrypt(iv: ByteArray, ciphertext: ByteArray): String? {
        decryptCalls++
        if (decryptFails) return null
        if (!iv.contentEquals(IV)) return null
        return String(xor(ciphertext), Charsets.UTF_8)
    }

    override fun deleteKey(): Boolean {
        keyDeleteCalls++
        return true
    }

    private fun xor(input: ByteArray): ByteArray = ByteArray(input.size) { i ->
        (input[i].toInt() xor 0x5A).toByte()
    }

    companion object {
        val IV = byteArrayOf(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12)
    }
}
