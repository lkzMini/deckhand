package com.deckhand.app.platform

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import com.deckhand.app.core.EncryptedToken
import com.deckhand.app.core.KeyValueStore
import com.deckhand.app.core.TokenCipher
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** AES-GCM encryption with a non-exportable key stored in the Android Keystore. */
class KeystoreTokenCipher(
    private val alias: String = "deckhand_device_token",
) : TokenCipher {
    override fun encrypt(plaintext: String): EncryptedToken? {
        return try {
            val cipher = Cipher.getInstance(TRANSFORMATION)
            cipher.init(Cipher.ENCRYPT_MODE, getOrCreateKey())
            val ciphertext = cipher.doFinal(plaintext.toByteArray(Charsets.UTF_8))
            EncryptedToken(cipher.iv, ciphertext)
        } catch (_: Exception) {
            null
        }
    }

    override fun decrypt(iv: ByteArray, ciphertext: ByteArray): String? {
        return try {
            val key = existingKey() ?: return null
            val cipher = Cipher.getInstance(TRANSFORMATION)
            cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(GCM_TAG_BITS, iv))
            val plaintext = cipher.doFinal(ciphertext)
            String(plaintext, Charsets.UTF_8)
        } catch (_: Exception) {
            null
        }
    }

    override fun deleteKey(): Boolean {
        return try {
            val keyStore = loadKeyStore()
            if (keyStore.containsAlias(alias)) {
                keyStore.deleteEntry(alias)
            }
            true
        } catch (_: Exception) {
            false
        }
    }

    private fun getOrCreateKey(): SecretKey {
        existingKey()?.let { return it }
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
        val spec = KeyGenParameterSpec.Builder(
            alias,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
        )
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .setRandomizedEncryptionRequired(true)
            .build()
        generator.init(spec)
        return generator.generateKey()
    }

    private fun existingKey(): SecretKey? {
        val keyStore = loadKeyStore()
        return keyStore.getKey(alias, null) as? SecretKey
    }

    private fun loadKeyStore(): KeyStore {
        val keyStore = KeyStore.getInstance(ANDROID_KEYSTORE)
        keyStore.load(null)
        return keyStore
    }

    companion object {
        private const val ANDROID_KEYSTORE = "AndroidKeyStore"
        private const val TRANSFORMATION = "AES/GCM/NoPadding"
        private const val GCM_TAG_BITS = 128
    }
}

/** Private SharedPreferences storage for the encrypted token and non-secret session metadata. */
class SharedPreferencesStore(context: Context) : KeyValueStore {
    private val preferences = context.applicationContext.getSharedPreferences(
        "deckhand_session",
        Context.MODE_PRIVATE,
    )

    override fun getString(key: String): String? = preferences.getString(key, null)

    override fun putStrings(values: Map<String, String?>): Boolean {
        val editor = preferences.edit()
        for ((key, value) in values) {
            if (value == null) editor.remove(key) else editor.putString(key, value)
        }
        return editor.commit()
    }

    override fun clear(): Boolean = preferences.edit().clear().commit()
}
