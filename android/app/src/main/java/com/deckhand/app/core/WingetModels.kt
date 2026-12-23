package com.deckhand.app.core

import org.json.JSONArray
import org.json.JSONObject

enum class WingetPhase(val wireName: String) {
    IDLE("idle"),
    SCANNING("scanning"),
    UPGRADING("upgrading"),
}

enum class UpdateStatus(val wireName: String) {
    AVAILABLE("available"),
    QUEUED("queued"),
    UPGRADING("upgrading"),
    DONE("done"),
    RESTART_REQUIRED("restartRequired"),
    FAILED("failed"),
    CANCELLED("cancelled"),
}

data class UpdateItem(
    val id: String,
    val name: String,
    val installedVersion: String,
    val availableVersion: String,
    val status: UpdateStatus,
    val errorCode: String?,
) {
    val selectable: Boolean
        get() = status == UpdateStatus.AVAILABLE || status == UpdateStatus.FAILED || status == UpdateStatus.CANCELLED
}

data class WingetState(
    val phase: WingetPhase,
    val scanned: Boolean,
    val scanError: String?,
    val cancelling: Boolean,
    val items: List<UpdateItem>,
)

object WingetCodec {
    fun parse(body: String): WingetState? {
        val root = Json.parseObjectOrNull(body) ?: return null
        val phase = root.requiredNonBlankString("phase")
        return WingetState(
            phase = enumValues<WingetPhase>().firstOrNull { it.wireName == phase } ?: return null,
            scanned = root.optionalString("scannedAtUtc") != null,
            scanError = root.optionalString("scanError"),
            cancelling = root.requiredBoolean("cancelling") ?: return null,
            items = root.requiredList("items") { item ->
                val status = item.requiredNonBlankString("status")
                UpdateItem(
                    item.requiredNonBlankString("id") ?: return@requiredList null,
                    item.requiredNonBlankString("name") ?: return@requiredList null,
                    item.requiredNonBlankString("installedVersion") ?: return@requiredList null,
                    item.requiredNonBlankString("availableVersion") ?: return@requiredList null,
                    enumValues<UpdateStatus>().firstOrNull { it.wireName == status } ?: return@requiredList null,
                    item.optionalString("error"),
                )
            } ?: return null,
        )
    }

    fun upgradeBody(ids: Collection<String>, confirmAll: Boolean): String =
        JSONObject()
            .put("ids", JSONArray(ids))
            .put("confirm", true)
            .put("confirmAll", confirmAll)
            .toString()
}

object UpdateLogic {
    private const val NAMES_SHOWN = 8

    /** Drops ids that can no longer be selected, for example after a new scan. */
    fun prune(state: WingetState?, selected: Set<String>): Set<String> {
        val selectable = selectableIds(state)
        return selected.filterTo(LinkedHashSet()) { it in selectable }
    }

    fun selectableIds(state: WingetState?): Set<String> {
        if (state == null || state.phase != WingetPhase.IDLE) return emptySet()
        return state.items.filter { it.selectable }.mapTo(LinkedHashSet()) { it.id }
    }

    /** Upgrading everything needs a second confirmation, here and on the PC. */
    fun isEverything(state: WingetState, ids: Set<String>): Boolean =
        ids.size > 1 && ids == selectableIds(state)

    /** Null when the selection is empty or no longer matches the list. */
    fun confirmation(state: WingetState, ids: Set<String>): Confirmation? {
        if (ids.isEmpty() || !selectableIds(state).containsAll(ids)) return null
        val names = state.items.filter { it.id in ids }.map { it.name }
        val shown = names.take(NAMES_SHOWN).joinToString("\n") { "• $it" }
        val more = if (names.size > NAMES_SHOWN) "\n…and ${names.size - NAMES_SHOWN} more" else ""
        return Confirmation(
            if (names.size == 1) "Update this app?" else "Update ${names.size} apps?",
            "$shown$more\n\nRunning apps may be closed. Windows may ask for administrator permission on the PC; " +
                "approve it there.",
            "Update",
        )
    }

    fun everythingConfirmation(state: WingetState, ids: Set<String>): Confirmation? {
        if (!isEverything(state, ids)) return null
        return Confirmation(
            "Really update everything?",
            "This is every pending update (${ids.size}). It can take a long time and interrupt what runs on the PC.",
            "Update everything",
        )
    }

    fun versions(item: UpdateItem): String = "${item.installedVersion} → ${item.availableVersion}"

    /** Null while there is nothing to say about the item. */
    fun statusText(item: UpdateItem): String? = when (item.status) {
        UpdateStatus.AVAILABLE -> null
        UpdateStatus.QUEUED -> "Waiting"
        UpdateStatus.UPGRADING -> "Updating… Check the PC for a permission prompt."
        UpdateStatus.DONE -> "Updated"
        UpdateStatus.RESTART_REQUIRED -> "Updated. Restart the PC to finish."
        UpdateStatus.CANCELLED -> "Skipped"
        UpdateStatus.FAILED -> ErrorMapper.codeMessage(item.errorCode)
    }

    /** One line about the whole job for the banner, or null. */
    fun summary(state: WingetState): String? = when (state.phase) {
        WingetPhase.SCANNING -> "Looking for updates on the PC…"
        WingetPhase.UPGRADING -> {
            val current = state.items.firstOrNull { it.status == UpdateStatus.UPGRADING }
            val waiting = state.items.count { it.status == UpdateStatus.QUEUED }
            val name = current?.name ?: "apps"
            when {
                state.cancelling -> "Finishing $name. The rest is skipped."
                waiting == 0 -> "Updating $name."
                else -> "Updating $name. $waiting more to go."
            }
        }
        WingetPhase.IDLE -> state.scanError?.let { ErrorMapper.codeMessage(it) }
    }
}
