package com.deckhand.app.core

import java.text.DateFormat
import java.text.ParseException
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone

enum class AlertLevel(val wireName: String) {
    NORMAL("normal"),
    WARNING("warning"),
    CRITICAL("critical"),
}

enum class TemperatureKind(val wireName: String, val label: String) {
    CPU("cpu", "CPU"),
    GPU("gpu", "GPU"),
    STORAGE("storage", "Drive"),
    MOTHERBOARD("motherboard", "Motherboard"),
}

/** Whether the optional service that reads administrator-only sensors is delivering data. */
enum class SensorService(val wireName: String) {
    CONNECTED("connected"),
    DRIVER_MISSING("driverMissing"),
    NOT_RUNNING("notRunning"),
}

data class DiskUsage(
    val name: String,
    val usedBytes: Long,
    val totalBytes: Long,
    val activePercent: Double,
    val readBytesPerSecond: Double,
    val writeBytesPerSecond: Double,
)

data class Temperature(val name: String, val kind: TemperatureKind, val celsius: Double, val level: AlertLevel)

data class HardwareEvent(val timeUtc: String, val eventId: Long, val severity: String, val description: String)

/** [available] is false when the PC could not read its event log, which is not the same as no errors. */
data class HardwareErrors(
    val available: Boolean,
    val level: AlertLevel,
    val recentErrors: Long,
    val recentCorrected: Long,
    val events: List<HardwareEvent>,
)

data class MonitorState(
    val alertLevel: AlertLevel,
    val cpuPercent: Double,
    val gpuName: String?,
    val gpuPercent: Double?,
    val memoryUsedBytes: Long,
    val memoryTotalBytes: Long,
    val disks: List<DiskUsage>,
    val receivedBytesPerSecond: Double,
    val sentBytesPerSecond: Double,
    val temperatures: List<Temperature>,
    val sensorService: SensorService,
    val hardwareErrors: HardwareErrors,
)

object MonitorCodec {
    fun parse(body: String): MonitorState? {
        val root = Json.parseObjectOrNull(body) ?: return null
        val memory = root.optJSONObject("memory") ?: return null
        val network = root.optJSONObject("network") ?: return null
        val whea = root.optJSONObject("whea") ?: return null
        val gpu = root.optJSONObject("gpu")
        val serviceName = root.requiredNonBlankString("sensorService")
        return MonitorState(
            alertLevel = level(root.optionalString("alertLevel")) ?: return null,
            cpuPercent = root.optJSONObject("cpu")?.requiredDouble("loadPercent") ?: return null,
            gpuName = gpu?.requiredNonBlankString("name"),
            gpuPercent = gpu?.requiredDouble("loadPercent"),
            memoryUsedBytes = memory.requiredLong("usedBytes") ?: return null,
            memoryTotalBytes = memory.requiredLong("totalBytes") ?: return null,
            disks = root.requiredList("disks") { item ->
                DiskUsage(
                    item.requiredNonBlankString("name") ?: return@requiredList null,
                    item.requiredLong("usedBytes") ?: return@requiredList null,
                    item.requiredLong("totalBytes") ?: return@requiredList null,
                    item.requiredDouble("activePercent") ?: return@requiredList null,
                    item.requiredDouble("readBytesPerSecond") ?: return@requiredList null,
                    item.requiredDouble("writeBytesPerSecond") ?: return@requiredList null,
                )
            } ?: return null,
            receivedBytesPerSecond = network.requiredDouble("receivedBytesPerSecond") ?: return null,
            sentBytesPerSecond = network.requiredDouble("sentBytesPerSecond") ?: return null,
            temperatures = root.requiredList("temperatures") { item ->
                val kind = item.requiredNonBlankString("kind")
                Temperature(
                    item.requiredNonBlankString("name") ?: return@requiredList null,
                    enumValues<TemperatureKind>().firstOrNull { it.wireName == kind } ?: return@requiredList null,
                    item.requiredDouble("celsius") ?: return@requiredList null,
                    level(item.optionalString("level")) ?: return@requiredList null,
                )
            } ?: return null,
            sensorService = enumValues<SensorService>().firstOrNull { it.wireName == serviceName } ?: return null,
            hardwareErrors = HardwareErrors(
                available = whea.requiredBoolean("available") ?: return null,
                level = level(whea.optionalString("level")) ?: return null,
                recentErrors = whea.requiredLong("recentErrors") ?: return null,
                recentCorrected = whea.requiredLong("recentCorrected") ?: return null,
                events = whea.requiredList("events") { item ->
                    HardwareEvent(
                        item.requiredNonBlankString("timeUtc") ?: return@requiredList null,
                        item.requiredLong("eventId") ?: return@requiredList null,
                        item.requiredNonBlankString("severity") ?: return@requiredList null,
                        item.optionalString("description") ?: return@requiredList null,
                    )
                } ?: return null,
            ),
        )
    }

    private fun level(name: String?): AlertLevel? = enumValues<AlertLevel>().firstOrNull { it.wireName == name }
}

/** One card of the monitor. [percent] draws a bar; [opensDetails] is set on the hardware error card. */
data class MonitorCard(
    val key: String,
    val title: String,
    val value: String,
    val detail: String,
    val percent: Int?,
    val level: AlertLevel,
    val opensDetails: Boolean = false,
)

object MonitorCards {
    const val KEY_HARDWARE_ERRORS = "whea"
    private const val UNITS = "KMGT"

    fun build(state: MonitorState): List<MonitorCard> {
        val cards = ArrayList<MonitorCard>()
        cards.add(load("cpu", "CPU", state.cpuPercent, "Load"))
        if (state.gpuName != null) {
            if (state.gpuPercent != null) {
                cards.add(load("gpu", "GPU", state.gpuPercent, state.gpuName))
            } else {
                cards.add(MonitorCard("gpu", "GPU", "—", state.gpuName, null, AlertLevel.NORMAL))
            }
        }
        val memoryPercent = share(state.memoryUsedBytes, state.memoryTotalBytes)
        cards.add(
            load(
                "memory",
                "Memory",
                memoryPercent,
                "${bytes(state.memoryUsedBytes.toDouble())} of ${bytes(state.memoryTotalBytes.toDouble())}",
            ),
        )
        state.temperatures.forEachIndexed { index, reading ->
            val detail = when (reading.level) {
                AlertLevel.CRITICAL -> "Too hot"
                AlertLevel.WARNING -> "High"
                AlertLevel.NORMAL -> "${reading.kind.label} temperature"
            }
            cards.add(MonitorCard("temperature:$index", reading.name, degrees(reading.celsius), detail, null, reading.level))
        }
        cards.add(
            MonitorCard(
                "network",
                "Network",
                "↓ ${bytes(state.receivedBytesPerSecond)}/s",
                "↑ ${bytes(state.sentBytesPerSecond)}/s",
                null,
                AlertLevel.NORMAL,
            ),
        )
        for (disk in state.disks) {
            cards.add(
                MonitorCard(
                    "disk:${disk.name}",
                    "Disk ${disk.name} ${bytes((disk.totalBytes - disk.usedBytes).toDouble())} free",
                    "${percent(disk.activePercent)}% active",
                    "R ${bytes(disk.readBytesPerSecond)}/s  W ${bytes(disk.writeBytesPerSecond)}/s",
                    percent(share(disk.usedBytes, disk.totalBytes)),
                    AlertLevel.NORMAL,
                ),
            )
        }
        cards.add(hardwareErrorCard(state.hardwareErrors))
        return cards
    }

    /** What needs attention, or null. Shown above the cards so it is visible without scrolling. */
    fun alert(state: MonitorState): String? {
        val parts = ArrayList<String>()
        val errors = state.hardwareErrors
        if (errors.recentErrors > 0) {
            parts.add("${count(errors.recentErrors, "hardware error")} in the last 7 days.")
        }
        if (errors.recentCorrected > 0) {
            parts.add("${count(errors.recentCorrected, "corrected hardware error")} in the last 7 days.")
        }
        for (reading in state.temperatures.filter { it.level != AlertLevel.NORMAL }) {
            parts.add("${reading.name} is at ${degrees(reading.celsius)}.")
        }
        return if (parts.isEmpty()) null else parts.joinToString(" ")
    }

    /** Why some temperatures are missing, or null when all sources work. */
    fun sensorNotice(service: SensorService): String? = when (service) {
        SensorService.CONNECTED -> null
        SensorService.NOT_RUNNING ->
            "CPU and drive temperatures need the optional sensor service, which is not running on the PC."
        SensorService.DRIVER_MISSING ->
            "The sensor service is running, but CPU temperatures need the PawnIO driver on the PC."
    }

    fun eventsText(errors: HardwareErrors, timeZone: TimeZone, locale: Locale): String = when {
        !errors.available -> "The PC could not read its hardware error log."
        errors.events.isEmpty() -> "Windows has not logged any hardware error in the last 30 days."
        else -> errors.events.joinToString("\n\n") { event ->
            "${localTime(event.timeUtc, timeZone, locale)}\n${event.description} (event ${event.eventId})"
        }
    }

    fun bytes(value: Double): String {
        if (value < 1024) return "${maxOf(0.0, value).toLong()} B"
        var scaled = value / 1024
        var unit = 0
        while (scaled >= 1000 && unit < UNITS.length - 1) {
            scaled /= 1024
            unit++
        }
        val number = if (scaled < 10) String.format(Locale.ROOT, "%.1f", scaled) else Math.round(scaled).toString()
        return "$number ${UNITS[unit]}B"
    }

    private fun hardwareErrorCard(errors: HardwareErrors): MonitorCard {
        val value = when {
            !errors.available -> "Unknown"
            errors.events.isEmpty() -> "None"
            else -> errors.events.size.toString()
        }
        val detail = when {
            !errors.available -> "Log not readable"
            errors.events.isEmpty() -> "WHEA, last 30 days"
            else -> "Tap for details"
        }
        return MonitorCard(KEY_HARDWARE_ERRORS, "Hardware errors", value, detail, null, errors.level, opensDetails = true)
    }

    private fun load(key: String, title: String, value: Double, detail: String): MonitorCard {
        val rounded = percent(value)
        return MonitorCard(key, title, "$rounded%", detail, rounded, AlertLevel.NORMAL)
    }

    private fun localTime(timeUtc: String, timeZone: TimeZone, locale: Locale): String {
        // java.time needs API 26. The PC sends ISO 8601 in UTC; fractions of a second do not matter here.
        val parser = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", Locale.ROOT)
        parser.timeZone = TimeZone.getTimeZone("UTC")
        val time: Date = try {
            parser.parse(timeUtc.take(19))
        } catch (_: ParseException) {
            null
        } ?: return timeUtc
        val format = DateFormat.getDateTimeInstance(DateFormat.MEDIUM, DateFormat.SHORT, locale)
        format.timeZone = timeZone
        return format.format(time)
    }

    private fun share(used: Long, total: Long): Double = if (total <= 0) 0.0 else used * 100.0 / total

    private fun percent(value: Double): Int = Math.round(value).toInt().coerceIn(0, 100)

    private fun degrees(celsius: Double): String = "${Math.round(celsius)} °C"

    private fun count(value: Long, noun: String): String = if (value == 1L) "1 $noun" else "$value ${noun}s"
}
