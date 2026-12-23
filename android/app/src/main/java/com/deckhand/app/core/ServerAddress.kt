package com.deckhand.app.core

import java.net.Inet6Address
import java.net.InetAddress
import java.util.Locale

data class ServerAddress(val host: String, val port: Int) {
    val baseUrl: String
        get() = "https://${hostHeader}:$port"

    val hostHeader: String
        get() = if (host.contains(':')) "[$host]" else host

    companion object {
        const val DEFAULT_PORT = 47470
    }
}

sealed class AddressValidation {
    data class Valid(val address: ServerAddress) : AddressValidation()
    data class Invalid(val message: String) : AddressValidation()
}

object ServerAddressParser {
    fun parse(rawHost: String?, rawPort: String?): AddressValidation {
        val originalHost = rawHost?.trim().orEmpty()
        if (originalHost.isEmpty()) {
            return AddressValidation.Invalid("Enter the PC's IP address.")
        }
        if (originalHost.any { it.isWhitespace() } ||
            originalHost.contains("://") ||
            originalHost.contains('/') ||
            originalHost.contains('@') ||
            originalHost.contains('?') ||
            originalHost.contains('#') ||
            originalHost.contains(',')
        ) {
            return AddressValidation.Invalid("Enter only the PC's IP address (no https://, port, or path).")
        }

        var host = originalHost
        if (host.startsWith("[") || host.endsWith("]")) {
            if (!host.startsWith("[") || !host.endsWith("]")) {
                return AddressValidation.Invalid("Enter a valid IP address.")
            }
            host = host.substring(1, host.length - 1)
            if (host.isEmpty()) {
                return AddressValidation.Invalid("Enter the PC's IP address.")
            }
        }

        val normalizedHost = when {
            host.contains(':') -> {
                if (!isIpv6Literal(host)) {
                    return AddressValidation.Invalid("Enter a valid IPv6 address without a port; the port has its own field.")
                }
                host.lowercase(Locale.ROOT)
            }
            isIpv4(host) -> host
            host.all { it in '0'..'9' || it == '.' } ->
                return AddressValidation.Invalid("Enter a valid IPv4 address or host name.")
            host.all { it in 'a'..'z' || it in 'A'..'Z' || it in '0'..'9' || it == '-' || it == '.' } -> {
                val lower = host.lowercase(Locale.ROOT)
                if (!isHostname(lower)) {
                    return AddressValidation.Invalid("Enter a valid IP address or host name.")
                }
                lower
            }
            else -> {
                return AddressValidation.Invalid("Enter a valid IP address or host name.")
            }
        }

        val portText = rawPort?.trim().orEmpty()
        val port = if (portText.isEmpty()) {
            ServerAddress.DEFAULT_PORT
        } else {
            if (!portText.all { it in '0'..'9' }) {
                return AddressValidation.Invalid("Enter a port number between 1 and 65535.")
            }
            portText.toIntOrNull()
                ?: return AddressValidation.Invalid("Enter a port number between 1 and 65535.")
        }
        if (port !in 1..65535) {
            return AddressValidation.Invalid("Enter a port number between 1 and 65535.")
        }
        return AddressValidation.Valid(ServerAddress(normalizedHost, port))
    }

    private fun isIpv4(value: String): Boolean {
        val parts = value.split('.')
        if (parts.size != 4) return false
        return parts.all { part ->
            part.isNotEmpty() && part.length <= 3 && part.all { it in '0'..'9' } &&
                (part.toIntOrNull() ?: -1) in 0..255
        }
    }

    private fun isIpv6Literal(value: String): Boolean {
        if (value.count { it == ':' } < 2) return false
        if (!value.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' || it == ':' || it == '.' }) {
            return false
        }
        return try {
            InetAddress.getByName(value) is Inet6Address
        } catch (_: Exception) {
            false
        }
    }

    private fun isHostname(value: String): Boolean {
        if (value.isEmpty() || value.length > 253) return false
        val labels = value.split('.')
        return labels.all { label ->
            label.length in 1..63 &&
                isAsciiLetterOrDigit(label.first()) &&
                isAsciiLetterOrDigit(label.last()) &&
                label.all { isAsciiLetterOrDigit(it) || it == '-' }
        }
    }

    private fun isAsciiLetterOrDigit(char: Char): Boolean =
        char in 'a'..'z' || char in '0'..'9'
}
