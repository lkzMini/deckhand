package com.deckhand.app

import android.app.AlertDialog
import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.GridView
import android.widget.TextView
import com.deckhand.app.core.MonitorCards
import java.util.Locale
import java.util.TimeZone

/** PC health. Read-only, and polled only while this screen is visible. */
class MonitorActivity : ScreenActivity(R.layout.activity_deck, NavTab.MONITOR) {
    private lateinit var adapter: MonitorAdapter
    private lateinit var grid: GridView
    private lateinit var emptyPanel: View
    private lateinit var emptyText: TextView
    private lateinit var emptyButton: Button
    private var detailsDialog: AlertDialog? = null

    private val monitor get() = deckhand.monitor
    private val onChanged: () -> Unit = { render() }

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        grid = findViewById(R.id.tile_grid)
        emptyPanel = findViewById(R.id.empty_panel)
        emptyText = findViewById(R.id.empty_text)
        emptyButton = findViewById(R.id.empty_button)
        emptyButton.setText(R.string.action_retry)
        emptyButton.setOnClickListener { monitor.refresh() }
        adapter = MonitorAdapter(this)
        grid.adapter = adapter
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
        emptyPanel.visibility = if (state == null) View.VISIBLE else View.GONE
        if (state == null) {
            emptyText.text = failure?.message ?: getString(R.string.monitor_loading)
            emptyButton.visibility = if (failure == null) View.GONE else View.VISIBLE
            showBanner(null, isError = false)
            return
        }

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
