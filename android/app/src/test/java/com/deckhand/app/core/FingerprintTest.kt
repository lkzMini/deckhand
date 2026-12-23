package com.deckhand.app.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class FingerprintTest {
    private val sha256OfEmpty =
        "E3:B0:C4:42:98:FC:1C:14:9A:FB:F4:C8:99:6F:B9:24:" +
            "27:AE:41:E4:64:9B:93:4C:A4:95:99:1B:78:52:B8:55"

    @Test
    fun formatsSha256AsColonSeparatedUppercaseHex() {
        assertEquals(sha256OfEmpty, Fingerprint.sha256(ByteArray(0)))
        assertEquals(95, sha256OfEmpty.length)
    }

    @Test
    fun normalizeAcceptsLowercaseAndOptionalSeparators() {
        assertEquals(sha256OfEmpty, Fingerprint.normalize(sha256OfEmpty.lowercase()))
        assertEquals(sha256OfEmpty, Fingerprint.normalize(sha256OfEmpty.replace(":", "")))
        assertEquals(sha256OfEmpty, Fingerprint.normalize(" ${sha256OfEmpty.lowercase().replace(":", " ")} "))
    }

    @Test
    fun normalizeRejectsWrongLengthAndNonHex() {
        assertNull(Fingerprint.normalize(""))
        assertNull(Fingerprint.normalize(sha256OfEmpty.dropLast(1)))
        assertNull(Fingerprint.normalize(sha256OfEmpty.dropLast(1) + "G"))
        assertNull(Fingerprint.normalize(sha256OfEmpty + "00"))
    }

    @Test
    fun matchesUsesNormalizedFingerprints() {
        assertTrue(Fingerprint.matches(sha256OfEmpty, sha256OfEmpty.lowercase().replace(":", "")))
        assertFalse(Fingerprint.matches(sha256OfEmpty, sha256OfEmpty.dropLast(1) + "4"))
        assertFalse(Fingerprint.matches("not-a-fingerprint", sha256OfEmpty))
        assertFalse(Fingerprint.matches(sha256OfEmpty, "not-a-fingerprint"))
    }

    @Test
    fun hexRoundTripsAndRejectsMalformedText() {
        val bytes = byteArrayOf(0x00, 0x0F, 0x7F, 0x80.toByte(), 0xFF.toByte())
        assertEquals("000F7F80FF", Hex.encode(bytes))
        assertTrue(bytes.contentEquals(Hex.decodeOrNull("000f7f80ff")))
        assertNull(Hex.decodeOrNull("000"))
        assertNull(Hex.decodeOrNull("00ZZ"))
    }
}
