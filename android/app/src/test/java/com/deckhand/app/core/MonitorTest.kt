package com.deckhand.app.core

import java.util.Locale
import java.util.TimeZone
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class MonitorTest {
    private val healthy = """
        {"alertLevel":"normal","cpu":{"loadPercent":12.6},"gpu":{"name":"Radeon","loadPercent":3},
         "memory":{"usedBytes":8589934592,"totalBytes":34359738368},
         "disks":[{"name":"C:","usedBytes":750,"totalBytes":1000,"activePercent":4.2,
                   "readBytesPerSecond":2048,"writeBytesPerSecond":0}],
         "network":{"receivedBytesPerSecond":1572864,"sentBytesPerSecond":512.4},
         "temperatures":[{"name":"GPU Core","kind":"gpu","celsius":54.4,"level":"normal"}],
         "sensorService":"notRunning",
         "whea":{"available":true,"level":"normal","recentErrors":0,"recentCorrected":0,"events":[]}}
    """.trimIndent()

    private val alerting = healthy
        .replace("\"alertLevel\":\"normal\"", "\"alertLevel\":\"critical\"")
        .replace("\"celsius\":54.4,\"level\":\"normal\"", "\"celsius\":96.2,\"level\":\"critical\"")
        .replace(
            "\"level\":\"normal\",\"recentErrors\":0,\"recentCorrected\":0,\"events\":[]",
            "\"level\":\"critical\",\"recentErrors\":1,\"recentCorrected\":2,\"events\":[" +
                "{\"timeUtc\":\"2026-12-20T10:15:30.1234567Z\",\"eventId\":18,\"severity\":\"error\"," +
                "\"description\":\"Fatal hardware error\"}]",
        )

    private fun cards(body: String) = MonitorCards.build(MonitorCodec.parse(body)!!).associateBy { it.key }

    @Test
    fun showsUsage() {
        val cards = cards(healthy)
        assertEquals("13%", cards.getValue("cpu").value)
        assertEquals(13, cards.getValue("cpu").percent)
        assertEquals("Radeon", cards.getValue("gpu").detail)
        assertEquals("25%", cards.getValue("memory").value)
        assertEquals("8.0 GB of 32 GB", cards.getValue("memory").detail)
        assertEquals(75, cards.getValue("disk:C:").percent)
        assertEquals("4% active", cards.getValue("disk:C:").value)
        assertEquals("↓ 1.5 MB/s", cards.getValue("network").value)
        assertEquals("↑ 512 B/s", cards.getValue("network").detail)
        assertEquals("54 °C", cards.getValue("temperature:0").value)
        assertEquals("None", cards.getValue("whea").value)
    }

    @Test
    fun healthyStateHasNoAlertButExplainsMissingSensors() {
        val state = MonitorCodec.parse(healthy)!!
        assertNull(MonitorCards.alert(state))
        assertNotNull(MonitorCards.sensorNotice(state.sensorService))
        assertNull(MonitorCards.sensorNotice(SensorService.CONNECTED))
    }

    @Test
    fun highlightsHardwareErrorsAndHighTemperatures() {
        val state = MonitorCodec.parse(alerting)!!
        assertEquals(AlertLevel.CRITICAL, state.alertLevel)
        assertEquals(
            "1 hardware error in the last 7 days. 2 corrected hardware errors in the last 7 days. GPU Core is at 96 °C.",
            MonitorCards.alert(state),
        )
        val cards = cards(alerting)
        assertEquals(AlertLevel.CRITICAL, cards.getValue("whea").level)
        assertEquals(AlertLevel.CRITICAL, cards.getValue("temperature:0").level)
        assertEquals("Too hot", cards.getValue("temperature:0").detail)
    }

    @Test
    fun listsEventsInLocalTime() {
        val errors = MonitorCodec.parse(alerting)!!.hardwareErrors
        val text = MonitorCards.eventsText(errors, TimeZone.getTimeZone("GMT+01:00"), Locale.UK)
        assertTrue(text, text.contains("11:15"))
        assertTrue(text, text.contains("Fatal hardware error (event 18)"))
    }

    @Test
    fun unreadableEventLogIsNotReportedAsHealthy() {
        val state = MonitorCodec.parse(healthy.replace("\"available\":true", "\"available\":false"))!!
        val card = MonitorCards.build(state).last()
        assertEquals("Unknown", card.value)
        assertTrue(MonitorCards.eventsText(state.hardwareErrors, TimeZone.getDefault(), Locale.UK).contains("could not"))
    }

    @Test
    fun gpuIsOptional() {
        val body = healthy.replace("\"gpu\":{\"name\":\"Radeon\",\"loadPercent\":3},", "")
        assertNull(cards(body)["gpu"])
        assertEquals("—", cards(healthy.replace(",\"loadPercent\":3}", "}")).getValue("gpu").value)
    }

    @Test
    fun rejectsIncompleteState() {
        assertNull(MonitorCodec.parse("{}"))
        assertNull(MonitorCodec.parse(healthy.replace("notRunning", "other")))
        assertNull(MonitorCodec.parse(healthy.replace("\"celsius\":54.4", "\"celsius\":\"54\"")))
    }

    @Test
    fun formatsBytes() {
        assertEquals("0 B", MonitorCards.bytes(-1.0))
        assertEquals("1.0 KB", MonitorCards.bytes(1024.0))
        assertEquals("1.0 GB", MonitorCards.bytes(1024.0 * 1024 * 1010))
        assertEquals("999 MB", MonitorCards.bytes(1024.0 * 1024 * 999))
    }
}
