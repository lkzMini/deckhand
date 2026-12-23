package com.deckhand.app.core

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ErrorMapperTest {
    private val address = ServerAddress("192.168.1.20", 47470)

    @Test
    fun networkMessagesAreClearAndAddressAware() {
        assertTrue(ErrorMapper.networkMessage(NetworkFailureKind.UNKNOWN_HOST, address).contains("192.168.1.20"))
        val refused = ErrorMapper.networkMessage(NetworkFailureKind.CONNECTION_REFUSED, address)
        assertTrue(refused.contains("47470"))
        assertTrue(refused.contains("agent is running"))
        assertTrue(ErrorMapper.networkMessage(NetworkFailureKind.TIMEOUT, address).contains("https://192.168.1.20:47470"))
        assertTrue(ErrorMapper.networkMessage(NetworkFailureKind.NO_ROUTE, address).contains("route"))
        val mismatch = ErrorMapper.networkMessage(NetworkFailureKind.PIN_MISMATCH, address)
        assertTrue(mismatch.contains("Nothing was sent"))
        assertTrue(mismatch.contains("pair again"))
        assertTrue(ErrorMapper.networkMessage(NetworkFailureKind.TLS_ERROR, address).contains("secure connection"))
        assertTrue(ErrorMapper.networkMessage(NetworkFailureKind.INVALID_RESPONSE, address).contains("unexpected response"))
        assertTrue(ErrorMapper.networkMessage(NetworkFailureKind.NETWORK_ERROR, address).contains("Network error"))
    }

    @Test
    fun pairingAndTokenUnauthorizedMessagesDifferByContext() {
        val pair = ErrorMapper.httpMessage(
            401,
            """{"error":"invalid_code","message":"Invalid or expired pairing code."}""",
            ErrorContext.PAIR,
        )
        assertTrue(pair.contains("pairing code"))
        assertTrue(pair.contains("new code"))

        val list = ErrorMapper.httpMessage(
            401,
            """{"error":"unauthorized","message":"A valid device token is required."}""",
            ErrorContext.LIST,
        )
        assertTrue(list.contains("revoked"))
        assertTrue(list.contains("Pair again"))

        val action = ErrorMapper.httpMessage(
            401,
            """{"error":"unauthorized","message":"A valid device token is required."}""",
            ErrorContext.ACTION,
        )
        assertTrue(action.contains("Pair again"))
    }

    @Test
    fun mapsKnownApiErrorsAndRetryAfter() {
        val invalidName = ErrorMapper.httpMessage(
            400,
            """{"error":"invalid_device_name","message":"bad"}""",
            ErrorContext.PAIR,
        )
        assertTrue(invalidName.contains("Device name"))

        val forbidden = ErrorMapper.httpMessage(
            403,
            """{"error":"force_close_not_allowed","message":"OBS force close is forbidden."}""",
            ErrorContext.ACTION,
        )
        assertTrue(forbidden.contains("Force close is not allowed"))

        val notFound = ErrorMapper.httpMessage(
            404,
            """{"error":"app_not_found","message":"not found"}""",
            ErrorContext.ACTION,
        )
        assertTrue(notFound.contains("allowlist"))

        val limitedBody = ErrorMapper.httpMessage(
            429,
            """{"error":"rate_limited","message":"slow","retryAfterSeconds":9}""",
            ErrorContext.PAIR,
            retryAfterHeaderSeconds = 30,
        )
        assertTrue(limitedBody.contains("9 seconds"))

        val limitedHeader = ErrorMapper.httpMessage(
            429,
            """{"error":"rate_limited","message":"slow"}""",
            ErrorContext.PAIR,
            retryAfterHeaderSeconds = 7,
        )
        assertTrue(limitedHeader.contains("7 seconds"))

        val limitedUnknown = ErrorMapper.httpMessage(429, "", ErrorContext.PAIR)
        assertTrue(limitedUnknown.contains("minute"))
    }

    @Test
    fun sanitizedServerFailuresDoNotEchoInternalMessages() {
        val launch = ErrorMapper.httpMessage(
            500,
            """{"error":"launch_failed","message":"C:\\secret\\path\\app.exe failed"}""",
            ErrorContext.ACTION,
        )
        assertTrue(launch.contains("could not launch"))
        assertFalse(launch.contains("secret"))
        assertFalse(launch.contains("app.exe"))

        val close = ErrorMapper.httpMessage(500, """{"error":"close_failed"}""", ErrorContext.ACTION)
        assertTrue(close.contains("could not close"))
        val force = ErrorMapper.httpMessage(500, """{"error":"force_close_failed"}""", ErrorContext.ACTION)
        assertTrue(force.contains("could not force close"))
        val other = ErrorMapper.httpMessage(500, """{"error":"unexpected"}""", ErrorContext.ACTION)
        assertTrue(other.contains("could not complete"))

        val unexpectedStatus = ErrorMapper.httpMessage(302, "", ErrorContext.LIST)
        assertTrue(unexpectedStatus.contains("unexpected response"))
        assertTrue(unexpectedStatus.contains("302"))
    }
}
