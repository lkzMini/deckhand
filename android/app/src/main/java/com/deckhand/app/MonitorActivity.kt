package com.deckhand.app

import android.app.AlertDialog
import android.os.Bundle
import android.view.View
import android.widget.GridView
import com.deckhand.app.core.MonitorCards
import java.util.Locale
import java.util.TimeZone

/** PC health. Read-only, and polled only while this screen is visible. */
class MonitorActivity : ScreenActivity(R.layout.activity_monitor, NavTab.MONITOR) {
    private lateinit var adapter: MonitorAdapter
    private lateinit var grid: GridView
    private var detailsDialog: AlertDialog? = null

    private val monitor get() = deckhand.monitor
    private val onChanged: () -> Unit = { render() }

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        grid = findViewById(R.id.tile_grid)
        adapter = MonitorAdapter(this)
        grid.adapter = adapter
        grid.columnWidth = scaledWithText(resources.getDimensionPixelSize(R.dimen.tile_column_width))
        grid.setOnItemClickListener { _, _, position, _ ->
            if (adapter.getItem(position).opensDetails) showHardwareErrors()
        }
    }

    override fun onScreenStarted() = monitor.attach(onChanged)

    override fun onScreenStopped() {
        monitor.detach(onChanged)
        detailsDialog?.dismiss()
        detailsDialog = null
    }

    private fun render() {
        val state = monitor.value
        val failure = monitor.failure
        grid.visibility = if (state == null) View.GONE else View.VISIBLE
        when {
            failure != null -> showChip(R.string.chip_offline, R.color.off)
            state != null -> showChip(R.string.chip_connected)
            else -> showChip(null)
        }
        if (state == null) {
            showEmpty(
                if (failure == null) R.drawable.ic_monitor else R.drawable.ic_warning,
                failure?.let { getString(R.string.offline_title) },
                failure?.message ?: getString(R.string.monitor_loading),
                failure?.let { R.string.action_retry to { monitor.refresh() } },
                failure?.let { R.string.action_connection_settings to { openConnection() } },
            )
            showBanner(null, isError = false)
            return
        }
        hideEmpty()

        adapter.submit(MonitorCards.build(state), monitor.stale)
        val alert = MonitorCards.alert(state)
        when {
            failure != null -> showBanner(failure.message, isError = true)
            alert != null -> showBanner(alert, isError = true)
            else -> showBanner(MonitorCards.sensorNotice(state.sensorService), isError = false)
        }
        updateMonitorAlert()
    }

    private fun showHardwareErrors() {
        val errors = monitor.value?.hardwareErrors ?: return
        detailsDialog?.dismiss()
        detailsDialog = AlertDialog.Builder(this, R.style.Theme_Deckhand_Dialog)
            .setTitle(R.string.monitor_errors_title)
            .setMessage(MonitorCards.eventsText(errors, TimeZone.getDefault(), Locale.getDefault()))
            .setPositiveButton(R.string.action_done, null)
            .show()
    }
}
