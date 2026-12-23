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
    STORAGE("storage", Texts.get("monitor_models.drive")),
    MOTHERBOARD("motherboard", Texts.get("monitor_models.motherboard")),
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
        cards.add(load("cpu", "CPU", state.cpuPercent, Texts.get("monitor_models.load")))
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
                Texts.get("monitor_models.memory"),
                memoryPercent,
                Texts.get("monitor_models.of", bytes(state.memoryUsedBytes.toDouble()), bytes(state.memoryTotalBytes.toDouble())),
            ),
        )
        state.temperatures.forEachIndexed { index, reading ->
            val detail = when (reading.level) {
                AlertLevel.CRITICAL -> Texts.get("monitor_models.too_hot")
                AlertLevel.WARNING -> Texts.get("monitor_models.high")
                AlertLevel.NORMAL -> Texts.get("monitor_models.temperature", reading.kind.label)
            }
            cards.add(MonitorCard("temperature:$index", reading.name, degrees(reading.celsius), detail, null, reading.level))
        }
        cards.add(
            MonitorCard(
                "network",
                Texts.get("monitor_models.network"),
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
                    Texts.get("monitor_models.disk_free", disk.name, bytes((disk.totalBytes - disk.usedBytes).toDouble())),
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
            parts.add(count(errors.recentErrors, Texts.get("monitor.recent_error"), Texts.get("monitor.recent_errors", errors.recentErrors)))
        }
        if (errors.recentCorrected > 0) {
            parts.add(count(errors.recentCorrected, Texts.get("monitor.corrected_error"), Texts.get("monitor.corrected_errors", errors.recentCorrected)))
        }
        for (reading in state.temperatures.filter { it.level != AlertLevel.NORMAL }) {
            parts.add(Texts.get("monitor_models.is_at", reading.name, degrees(reading.celsius)))
        }
        return if (parts.isEmpty()) null else parts.joinToString(" ")
    }

    /** Why some temperatures are missing, or null when all sources work. */
    fun sensorNotice(service: SensorService): String? = when (service) {
        SensorService.CONNECTED -> null
        SensorService.NOT_RUNNING ->
            Texts.get("monitor_models.cpu_and_drive_temperatures_need_the")
        SensorService.DRIVER_MISSING ->
            Texts.get("monitor_models.the_sensor_service_is_running_but")
    }

    fun eventsText(errors: HardwareErrors, timeZone: TimeZone, locale: Locale): String = when {
        !errors.available -> Texts.get("monitor_models.the_pc_could_not_read_its")
        errors.events.isEmpty() -> Texts.get("monitor_models.windows_has_not_logged_any_hardware")
        else -> errors.events.joinToString("\n\n") { event ->
            Texts.get("monitor_models.event", localTime(event.timeUtc, timeZone, locale), event.description, event.eventId)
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
            !errors.available -> Texts.get("monitor_models.unknown")
            errors.events.isEmpty() -> Texts.get("monitor_models.none")
            else -> errors.events.size.toString()
        }
        val detail = when {
            !errors.available -> Texts.get("monitor_models.log_not_readable")
            errors.events.isEmpty() -> Texts.get("monitor_models.whea_last_30_days")
            else -> Texts.get("monitor_models.tap_for_details")
        }
        return MonitorCard(KEY_HARDWARE_ERRORS, Texts.get("monitor_models.hardware_errors"), value, detail, null, errors.level, opensDetails = true)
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

    private fun count(value: Long, one: String, many: String): String = if (value == 1L) one else many
}
