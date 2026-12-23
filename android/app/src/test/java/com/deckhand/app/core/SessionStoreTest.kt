package com.deckhand.app.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class SessionStoreTest {
    private val address = ServerAddress("192.168.1.20", 47470)
    private val pin = Fingerprint.sha256("test-certificate".toByteArray())
    private val token = "T".repeat(43)
    private val session = StoredSession(address, pin, token, "device-1", "Moto G")

    @Test
    fun saveEncryptsTokenAndLoadRestoresSession() {
        val storage = FakeKeyValueStore()
        val cipher = FakeTokenCipher()
        val store = SessionStore(storage, cipher)

        assertTrue(store.save(session))
        val persisted = storage.values.values.joinToString("\n")
        assertFalse(persisted.contains(token))
        assertEquals(FakeTokenCipher.IV.size * 2, storage.values[SessionStore.KEY_TOKEN_IV]!!.length)
        assertTrue(storage.values[SessionStore.KEY_TOKEN_CIPHERTEXT]!!.length > token.length)

        assertEquals(session, store.load())
    }

    @Test
    fun updateAddressPreservesTokenPinAndEncryption() {
        val storage = FakeKeyValueStore()
        val cipher = FakeTokenCipher()
        val store = SessionStore(storage, cipher)
        assertTrue(store.save(session))
        val pinBefore = storage.values[SessionStore.KEY_PIN]
        val ivBefore = storage.values[SessionStore.KEY_TOKEN_IV]
        val tokenBefore = storage.values[SessionStore.KEY_TOKEN_CIPHERTEXT]
        val encryptCallsBefore = cipher.encryptCalls

        val newAddress = ServerAddress("192.168.1.99", 47500)
        assertTrue(store.updateAddress(newAddress))

        assertEquals(pinBefore, storage.values[SessionStore.KEY_PIN])
        assertEquals(ivBefore, storage.values[SessionStore.KEY_TOKEN_IV])
        assertEquals(tokenBefore, storage.values[SessionStore.KEY_TOKEN_CIPHERTEXT])
        assertEquals(encryptCallsBefore, cipher.encryptCalls)
        assertEquals(setOf(SessionStore.KEY_HOST, SessionStore.KEY_PORT), storage.lastPut?.keys)
        assertEquals(session.copy(address = newAddress), store.load())
    }

    @Test
    fun updateAddressWithoutStoredSessionFails() {
        val storage = FakeKeyValueStore()
        val store = SessionStore(storage, FakeTokenCipher())
        assertFalse(store.updateAddress(address))
        assertTrue(storage.values.isEmpty())
    }

    @Test
    fun decryptFailureTreatsDeviceAsUnpairedAndClearsData() {
        val storage = FakeKeyValueStore()
        val cipher = FakeTokenCipher()
        val store = SessionStore(storage, cipher)
        assertTrue(store.save(session))

        cipher.decryptFails = true
        assertNull(store.load())
        assertTrue(storage.values.isEmpty())
        assertEquals(1, cipher.keyDeleteCalls)
    }

    @Test
    fun encryptionFailureDoesNotPersistPlaintextOrMetadata() {
        val storage = FakeKeyValueStore()
        val cipher = FakeTokenCipher().apply { encryptFails = true }
        val store = SessionStore(storage, cipher)

        assertFalse(store.save(session))
        assertTrue(storage.values.isEmpty())
        assertFalse(storage.values.values.joinToString("\n").contains(token))
    }

    @Test
    fun corruptedOrPartialMetadataIsCleared() {
        val storage = FakeKeyValueStore()
        val cipher = FakeTokenCipher()
        val store = SessionStore(storage, cipher)
        assertTrue(store.save(session))

        storage.values[SessionStore.KEY_PIN] = "not-a-pin"
        assertNull(store.load())
        assertTrue(storage.values.isEmpty())
        assertTrue(cipher.keyDeleteCalls >= 1)

        val storage2 = FakeKeyValueStore(mapOf(SessionStore.KEY_HOST to "192.168.1.20"))
        val store2 = SessionStore(storage2, FakeTokenCipher())
        assertNull(store2.load())
        assertTrue(storage2.values.isEmpty())
    }

    @Test
    fun missingSessionReturnsNullWithoutDeletingKeystoreKey() {
        val storage = FakeKeyValueStore()
        val cipher = FakeTokenCipher()
        val store = SessionStore(storage, cipher)
        assertNull(store.load())
        assertEquals(0, cipher.keyDeleteCalls)
    }

    @Test
    fun clearRemovesValuesAndDeletesKeystoreKey() {
        val storage = FakeKeyValueStore()
        val cipher = FakeTokenCipher()
        val store = SessionStore(storage, cipher)
        assertTrue(store.save(session))
        assertTrue(store.clear())
        assertTrue(storage.values.isEmpty())
        assertEquals(1, cipher.keyDeleteCalls)
    }

    @Test
    fun saveRejectsInvalidSessionFields() {
        val storage = FakeKeyValueStore()
        val store = SessionStore(storage, FakeTokenCipher())
        assertFalse(store.save(StoredSession(address, "bad-pin", token, "d", "n")))
        assertFalse(store.save(session.copy(token = " ")))
        assertFalse(store.save(session.copy(deviceId = " ")))
        assertTrue(storage.values.isEmpty())
    }

    @Test
    fun loadNormalizesStoredFingerprint() {
        val storage = FakeKeyValueStore()
        val cipher = FakeTokenCipher()
        val store = SessionStore(storage, cipher)
        assertTrue(store.save(session))
        storage.values[SessionStore.KEY_PIN] = pin.lowercase().replace(":", "")
        val loaded = store.load()
        assertNotNull(loaded)
        assertEquals(pin, loaded!!.pinFingerprint)
    }
}
