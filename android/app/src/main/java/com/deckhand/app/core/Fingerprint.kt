package com.deckhand.app.core

import java.security.MessageDigest

/** Uppercase hexadecimal encoding used for certificate fingerprints and encrypted token parts. */
object Hex {
    private const val DIGITS = "0123456789ABCDEF"

    fun encode(bytes: ByteArray): String {
        val chars = CharArray(bytes.size * 2)
        for (i in bytes.indices) {
            val value = bytes[i].toInt() and 0xFF
            chars[i * 2] = DIGITS[value ushr 4]
            chars[i * 2 + 1] = DIGITS[value and 0x0F]
        }
        return String(chars)
    }

    fun decodeOrNull(text: String): ByteArray? {
        if (text.length % 2 != 0) return null
        val result = ByteArray(text.length / 2)
        for (i in result.indices) {
            val high = hexValue(text[i * 2])
            val low = hexValue(text[i * 2 + 1])
            if (high < 0 || low < 0) return null
            result[i] = ((high shl 4) or low).toByte()
        }
        return result
    }

    private fun hexValue(c: Char): Int = when (c) {
        in '0'..'9' -> c - '0'
        in 'A'..'F' -> c - 'A' + 10
        in 'a'..'f' -> c - 'a' + 10
        else -> -1
    }
}

/** SHA-256 certificate fingerprints formatted as colon-separated uppercase bytes. */
object Fingerprint {
    fun sha256(data: ByteArray): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(data)
        return Hex.encode(digest).chunked(2).joinToString(":")
    }

    /** Accepts lowercase, missing colons or whitespace and returns the canonical form. */
    fun normalize(value: String): String? {
        val compact = StringBuilder(64)
        for (c in value) {
            if (c == ':' || c.isWhitespace()) continue
            val upper = when (c) {
                in '0'..'9' -> c
                in 'a'..'f' -> c - ('a' - 'A')
                in 'A'..'F' -> c
                else -> return null
            }
            if (compact.length >= 64) return null
            compact.append(upper)
        }
        if (compact.length != 64) return null
        val text = compact.toString()
        return buildString(95) {
            for (i in text.indices) {
                if (i > 0 && i % 2 == 0) append(':')
                append(text[i])
            }
        }
    }

    fun matches(expected: String, actual: String): Boolean {
        val a = normalize(expected) ?: return false
        val b = normalize(actual) ?: return false
        return MessageDigest.isEqual(a.toByteArray(Charsets.US_ASCII), b.toByteArray(Charsets.US_ASCII))
    }
}
