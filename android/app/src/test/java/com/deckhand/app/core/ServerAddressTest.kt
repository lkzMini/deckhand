package com.deckhand.app.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ServerAddressTest {
    @Test
    fun acceptsIpv4AndTrimsInput() {
        val parsed = ServerAddressParser.parse(" 192.168.1.25 ", " 47470 ")
        assertTrue(parsed is AddressValidation.Valid)
        val address = (parsed as AddressValidation.Valid).address
        assertEquals("192.168.1.25", address.host)
        assertEquals(47470, address.port)
        assertEquals("https://192.168.1.25:47470", address.baseUrl)
        assertEquals("192.168.1.25", address.hostHeader)
    }

    @Test
    fun blankPortUsesDefault() {
        val parsed = ServerAddressParser.parse("10.0.0.5", "  ")
        assertEquals(ServerAddress("10.0.0.5", 47470), (parsed as AddressValidation.Valid).address)
        val parsedNull = ServerAddressParser.parse("10.0.0.5", null)
        assertEquals(ServerAddress("10.0.0.5", 47470), (parsedNull as AddressValidation.Valid).address)
    }

    @Test
    fun acceptsHostnamesAndNormalizesCase() {
        val parsed = ServerAddressParser.parse("MediaPC.Home.ARPA", "47471")
        assertEquals(ServerAddress("mediapc.home.arpa", 47471), (parsed as AddressValidation.Valid).address)
        val localhost = ServerAddressParser.parse("localhost", "")
        assertEquals(ServerAddress("localhost", 47470), (localhost as AddressValidation.Valid).address)
    }

    @Test
    fun acceptsIpv6WithBracketsAndBracketsItInUrls() {
        val parsed = ServerAddressParser.parse("[FD00::1]", "47470")
        val address = (parsed as AddressValidation.Valid).address
        assertEquals("fd00::1", address.host)
        assertEquals("https://[fd00::1]:47470", address.baseUrl)
        assertEquals("[fd00::1]", address.hostHeader)
    }

    @Test
    fun rejectsEmptyHostSchemePathPortInHostAndWhitespace() {
        assertTrue(ServerAddressParser.parse("", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("   ", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("https://192.168.1.2", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("192.168.1.2/status", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("user@192.168.1.2", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("192.168.1.2:47470", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("192.168 1.2", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("[fd00::1", "47470") is AddressValidation.Invalid)
    }

    @Test
    fun rejectsInvalidIpv4HostnamesAndPorts() {
        assertTrue(ServerAddressParser.parse("192.168.1.256", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("192.168.1", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("café.local", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("-bad.example", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("bad-.example", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("bad..example", "47470") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("192.168.1.2", "0") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("192.168.1.2", "65536") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("192.168.1.2", "abc") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("192.168.1.2", "-1") is AddressValidation.Invalid)
        assertTrue(ServerAddressParser.parse("192.168.1.2", "+1") is AddressValidation.Invalid)
    }
}
