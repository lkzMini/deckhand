package com.deckhand.app

import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.GridView
import android.widget.TextView
import com.deckhand.app.core.Confirmation
import com.deckhand.app.core.UpdateLogic
import com.deckhand.app.core.WingetCodec
import com.deckhand.app.core.WingetPhase

/** Pending winget upgrades. The user picks from the list the PC produced; ids are never typed. */
class UpdatesActivity : ScreenActivity(R.layout.activity_updates, NavTab.PC, R.string.updates_title) {
    private lateinit var adapter: UpdatesAdapter
    private lateinit var grid: GridView
    private lateinit var emptyText: TextView
    private lateinit var selectAllButton: Button
    private lateinit var mainButton: Button
    private var selected: Set<String> = emptySet()

    private val winget get() = deckhand.winget
    private val onChanged: () -> Unit = { render() }

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        grid = findViewById(R.id.updates_grid)
        emptyText = findViewById(R.id.empty_text)
        selectAllButton = findViewById(R.id.select_all_button)
        mainButton = findViewById(R.id.main_button)
        adapter = UpdatesAdapter(this)
        grid.adapter = adapter
        grid.setOnItemClickListener { _, _, position, _ -> toggle(adapter.getItem(position).id) }
        selectAllButton.setOnClickListener {
            val all = UpdateLogic.selectableIds(winget.value)
            selected = if (selected == all) emptySet() else all
            render()
        }
        selected = savedInstanceState?.getStringArrayList(KEY_SELECTED)?.toSet() ?: emptySet()
        if (savedInstanceState == null) winget.clearMessage()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putStringArrayList(KEY_SELECTED, ArrayList(selected))
    }

    override fun onScreenStarted() = winget.attach(onChanged)

    override fun onScreenStopped() = winget.detach(onChanged)

    private fun toggle(id: String) {
        selected = if (id in selected) selected - id else selected + id
        render()
    }

    private fun render() {
        val state = winget.value
        val failure = winget.failure
        // Keep the restored selection until the first answer after recreation.
        if (state != null) selected = UpdateLogic.prune(state, selected)
        val idle = state?.phase == WingetPhase.IDLE && !winget.stale && winget.busyKeys.isEmpty()
        val selectable = if (idle) UpdateLogic.selectableIds(state) else emptySet()

        adapter.submit(state?.items ?: emptyList(), selected, selectable)
        emptyText.visibility = if (state?.items.isNullOrEmpty()) View.VISIBLE else View.GONE
        emptyText.text = when {
            state == null -> failure?.message ?: getString(R.string.updates_loading)
            state.phase == WingetPhase.SCANNING -> getString(R.string.updates_scanning)
            !state.scanned -> getString(R.string.updates_not_scanned)
            state.scanError != null -> getString(R.string.updates_scan_failed)
            else -> getString(R.string.updates_none)
        }

        selectAllButton.visibility = if (selectable.size > 1) View.VISIBLE else View.GONE
        selectAllButton.setText(if (selected == selectable) R.string.updates_select_none else R.string.updates_select_all)
        when {
            state?.phase == WingetPhase.UPGRADING -> showMainButton(
                getString(R.string.updates_cancel),
                enabled = !state.cancelling && !winget.stale && winget.busyKeys.isEmpty(),
            ) { winget.command(KEY_CANCEL, "/api/winget/cancel") }
            selected.isNotEmpty() -> showMainButton(
                getString(R.string.updates_apply, selected.size),
                enabled = idle,
            ) { requestConfirmation(CONFIRM_SELECTED + selected.sorted().joinToString(",")) }
            else -> showMainButton(
                getString(R.string.updates_scan),
                enabled = idle,
            ) { winget.command(KEY_SCAN, "/api/winget/scan") }
        }

        val summary = state?.let { UpdateLogic.summary(it) }
        when {
            winget.message != null -> showBanner(winget.message, winget.messageIsError)
            state != null && failure != null -> showBanner(failure.message, isError = true)
            else -> showBanner(summary, isError = state?.phase == WingetPhase.IDLE)
        }
        syncConfirmation()
    }

    private fun showMainButton(text: String, enabled: Boolean, onClick: () -> Unit) {
        mainButton.text = text
        mainButton.isEnabled = enabled
        mainButton.setOnClickListener { onClick() }
    }

    /** The key carries the exact selection, so a dialog can never apply to a different one. */
    override fun confirmationFor(key: String): Confirmation? {
        val state = winget.value ?: return null
        if (winget.stale) return null
        val ids = idsOf(key)
        return if (key.startsWith(CONFIRM_EVERYTHING)) {
            UpdateLogic.everythingConfirmation(state, ids)
        } else {
            UpdateLogic.confirmation(state, ids)
        }
    }

    override fun onConfirmed(key: String) {
        val state = winget.value ?: return
        val ids = idsOf(key)
        val confirmedAll = key.startsWith(CONFIRM_EVERYTHING)
        if (!confirmedAll && UpdateLogic.isEverything(state, ids)) {
            requestConfirmation(CONFIRM_EVERYTHING + key.removePrefix(CONFIRM_SELECTED))
            return
        }
        winget.command(KEY_UPGRADE, "/api/winget/upgrade", WingetCodec.upgradeBody(ids, confirmedAll))
    }

    private fun idsOf(key: String): Set<String> = key.substringAfter('|').split(',').toSet()

    companion object {
        private const val KEY_SELECTED = "selected"
        private const val KEY_SCAN = "scan"
        private const val KEY_UPGRADE = "upgrade"
        private const val KEY_CANCEL = "cancel"
        private const val CONFIRM_SELECTED = "selected|"
        private const val CONFIRM_EVERYTHING = "everything|"
    }
}
