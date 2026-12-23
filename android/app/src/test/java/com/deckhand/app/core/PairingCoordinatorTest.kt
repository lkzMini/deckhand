package com.deckhand.app.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PairingCoordinatorTest {
    private val address = ServerAddress("192.168.1.20", 47470)
    private val fingerprint = Fingerprint.sha256("agent-certificate".toByteArray())
    private val token = "T".repeat(43)
    private val pairBody = """{"token":"$token","deviceId":"device-1","deviceName":"Moto G"}"""

    private fun coordinator(): Pair<PairingCoordinator, SessionStore> {
        val store = SessionStore(FakeKeyValueStore(), FakeTokenCipher())
        return PairingCoordinator(store) to store
    }

    @Test
    fun codeIsHeldUntilExplicitConfirmationAndPairingIsSingleFlight() {
        val (coordinator, store) = coordinator()
        assertNull(coordinator.beginObservation(address, "abcd-efgh", "  Moto G  "))
        assertTrue(coordinator.state is PairingState.Observing)
        assertNull(coordinator.beginPairing())
        assertTrue(coordinator.state is PairingState.Observing)

        assertTrue(coordinator.observationSucceeded(fingerprint.lowercase().replace(":", "")))
        val awaiting = coordinator.state as PairingState.AwaitingConfirmation
        assertEquals(address, awaiting.address)
        assertEquals("Moto G", awaiting.deviceName)
        assertEquals(fingerprint, awaiting.fingerprint)
        assertNull(store.load())

        val pending = coordinator.beginPairing()
        assertNotNull(pending)
        assertEquals("ABCDEFGH", pending!!.code)
        assertEquals("Moto G", pending.deviceName)
        assertEquals(fingerprint, pending.fingerprint)
        assertEquals(address, pending.address)
        assertTrue(coordinator.state is PairingState.Pairing)
        assertNull(coordinator.beginPairing())
    }

    @Test
    fun validPairingResponseStoresSessionOnce() {
        val storage = FakeKeyValueStore()
        val cipher = FakeTokenCipher()
        val store = SessionStore(storage, cipher)
        val coordinator = PairingCoordinator(store)
        assertNull(coordinator.beginObservation(address, "ABCD-EFGH", "Moto G"))
        assertTrue(coordinator.observationSucceeded(fingerprint))
        assertNotNull(coordinator.beginPairing())

        val outcome = coordinator.completePairing(TransportResult.HttpResponse(200, pairBody))
        assertTrue(outcome is PairOutcome.Success)
        val session = (outcome as PairOutcome.Success).session
        assertEquals(address, session.address)
        assertEquals(fingerprint, session.pinFingerprint)
        assertEquals(token, session.token)
        assertEquals("device-1", session.deviceId)
        assertEquals("Moto G", session.deviceName)
        assertTrue(coordinator.state is PairingState.Paired)
        assertEquals(session, store.load())
        assertEquals(1, cipher.encryptCalls)
        assertFalse(storage.values.values.joinToString("\n").contains(token))

        assertEquals(PairOutcome.Ignored, coordinator.completePairing(TransportResult.HttpResponse(200, pairBody)))
        assertEquals(1, cipher.encryptCalls)
    }

    @Test
    fun networkFailureReportsPinMismatchWithoutStoringAnything() {
        val (coordinator, store) = coordinator()
        assertNull(coordinator.beginObservation(address, "ABCD-EFGH", "Moto G"))
        assertTrue(coordinator.observationSucceeded(fingerprint))
        assertNotNull(coordinator.beginPairing())

        val outcome = coordinator.completePairing(TransportResult.Failure(NetworkFailureKind.PIN_MISMATCH))
        assertTrue(outcome is PairOutcome.Failure)
        val message = (outcome as PairOutcome.Failure).message
        assertTrue(message.contains("different certificate"))
        assertTrue(message.contains("Nothing was sent"))
        assertTrue(message.contains("pair again", ignoreCase = true))
        assertTrue(coordinator.state is PairingState.Idle)
        assertNull(store.load())
        assertNull(coordinator.beginPairing())

        // A fresh attempt is possible after a failure.
        assertNull(coordinator.beginObservation(address, "ABCD-EFGH", "Moto G"))
        assertTrue(coordinator.state is PairingState.Observing)
    }

    @Test
    fun httpErrorsMapToClearPairingMessages() {
        fun failWith(result: TransportResult): String {
            val (coordinator, store) = coordinator()
            assertNull(coordinator.beginObservation(address, "ABCD-EFGH", "Moto G"))
            assertTrue(coordinator.observationSucceeded(fingerprint))
            assertNotNull(coordinator.beginPairing())
            val outcome = coordinator.completePairing(result)
            assertTrue(outcome is PairOutcome.Failure)
            assertTrue(coordinator.state is PairingState.Idle)
            assertNull(store.load())
            return (outcome as PairOutcome.Failure).message
        }

        val invalidCode = failWith(
            TransportResult.HttpResponse(401, """{"error":"invalid_code","message":"Invalid or expired pairing code."}"""),
        )
        assertTrue(invalidCode.contains("pairing code", ignoreCase = true))
        assertTrue(invalidCode.contains("new code", ignoreCase = true))

        val invalidName = failWith(
            TransportResult.HttpResponse(400, """{"error":"invalid_device_name","message":"bad"}"""),
        )
        assertTrue(invalidName.contains("Device name"))

        val limited = failWith(
            TransportResult.HttpResponse(429, """{"error":"rate_limited","message":"slow down","retryAfterSeconds":14}"""),
        )
        assertTrue(limited.contains("14 seconds"))

        val malformed = failWith(TransportResult.HttpResponse(200, """{"token":"short"}"""))
        assertTrue(malformed.contains("unexpected response"))
    }

    @Test
    fun storageFailureDoesNotReportSuccess() {
        val storage = FakeKeyValueStore().apply { putResult = false }
        val coordinator = PairingCoordinator(SessionStore(storage, FakeTokenCipher()))
        assertNull(coordinator.beginObservation(address, "ABCD-EFGH", "Moto G"))
        assertTrue(coordinator.observationSucceeded(fingerprint))
        assertNotNull(coordinator.beginPairing())

        val outcome = coordinator.completePairing(TransportResult.HttpResponse(200, pairBody))
        assertTrue(outcome is PairOutcome.Failure)
        assertTrue((outcome as PairOutcome.Failure).message.contains("could not be stored securely"))
        assertTrue(coordinator.state is PairingState.Idle)
    }

    @Test
    fun cancelClearsPendingCodeAndPreventsLateConfirmation() {
        val (coordinator, store) = coordinator()
        assertNull(coordinator.beginObservation(address, "ABCD-EFGH", "Moto G"))
        assertTrue(coordinator.observationSucceeded(fingerprint))
        assertTrue(coordinator.cancel())
        assertTrue(coordinator.state is PairingState.Idle)
        assertNull(coordinator.beginPairing())
        assertNull(store.load())

        assertNull(coordinator.beginObservation(address, "WXYZ-2345", "Moto G"))
        assertTrue(coordinator.observationSucceeded(fingerprint))
        val pending = coordinator.beginPairing()
        assertEquals("WXYZ2345", pending!!.code)
        assertFalse(coordinator.cancel())
        assertTrue(coordinator.state is PairingState.Pairing)
    }

    @Test
    fun observationFailureAndBadObservedFingerprintResetCleanly() {
        val (coordinator, _) = coordinator()
        assertNull(coordinator.beginObservation(address, "ABCD-EFGH", "Moto G"))
        assertFalse(coordinator.observationSucceeded("bad-fingerprint"))
        // A malformed fingerprint is rejected while still observing.
        assertTrue(coordinator.state is PairingState.Observing)
        coordinator.observationFailed()
        assertTrue(coordinator.state is PairingState.Idle)
        assertNull(coordinator.beginPairing())
    }

    @Test
    fun resetPairedStateAllowsRepairingWithoutRestartingApplication() {
        val (coordinator, _) = coordinator()
        assertNull(coordinator.beginObservation(address, "ABCD-EFGH", "Moto G"))
        assertTrue(coordinator.observationSucceeded(fingerprint))
        assertNotNull(coordinator.beginPairing())
        assertTrue(coordinator.completePairing(TransportResult.HttpResponse(200, pairBody)) is PairOutcome.Success)
        assertTrue(coordinator.state is PairingState.Paired)

        assertTrue(coordinator.resetPairedState())
        assertTrue(coordinator.state is PairingState.Idle)
        assertFalse(coordinator.resetPairedState())
        assertNull(coordinator.beginObservation(address, "ABCD-EFGH", "Moto G"))
    }

    @Test
    fun validatesCodeAndDeviceName() {
        val (coordinator, _) = coordinator()
        assertNotNull(coordinator.beginObservation(address, "ABCD", "Moto G"))
        assertNotNull(coordinator.beginObservation(address, "ABCD-EFG0", "Moto G"))
        assertNotNull(coordinator.beginObservation(address, "ABCD-EFGH", " "))
        assertNotNull(coordinator.beginObservation(address, "ABCD-EFGH", "x".repeat(65)))
        assertNotNull(coordinator.beginObservation(address, "ABCD-EFGH", "bad\u0007name"))
        assertTrue(coordinator.state is PairingState.Idle)

        assertEquals("ABCDEFGH", PairingInput.normalizeCode(" abcd - efgh "))
        assertEquals("ABCD-EFGH", PairingInput.formatCodeForDisplay("ABCDEFGH"))
        assertEquals("Moto G", PairingInput.normalizeDeviceName("  Moto G  "))
        assertNull(PairingInput.normalizeCode("ABCD-EFG0"))
        assertNull(PairingInput.normalizeCode("ABCD-EFGHI"))
        assertNull(PairingInput.normalizeCode(null))
        assertNull(PairingInput.normalizeDeviceName(""))
        assertNull(PairingInput.normalizeDeviceName("x".repeat(65)))
        assertNull(PairingInput.normalizeDeviceName("line\nbreak"))
    }
}
