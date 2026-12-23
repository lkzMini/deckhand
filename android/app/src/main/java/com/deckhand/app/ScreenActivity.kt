package com.deckhand.app

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.TextView
import com.deckhand.app.core.AlertLevel
import com.deckhand.app.core.Confirmation
import com.deckhand.app.platform.DeckhandController

/** The main screens, in the order of the navigation bar. */
enum class NavTab(val buttonId: Int, val titleResource: Int, val activity: Class<out Activity>) {
    DECK(R.id.nav_deck, R.string.nav_deck, MainActivity::class.java),
    APPS(R.id.nav_apps, R.string.nav_apps, AppsActivity::class.java),
    PC(R.id.nav_pc, R.string.nav_pc, PcActivity::class.java),
    MONITOR(R.id.nav_monitor, R.string.nav_monitor, MonitorActivity::class.java),
}

/**
 * Shared behavior of the main screens: header, navigation bar, status banner, and one confirmation
 * dialog that survives rotation. The deck is the root; every other tab sits directly on top of it.
 * With a [subTitle] the screen is a detail of its tab: no navigation bar, and a Back button instead.
 */
abstract class ScreenActivity(
    private val layoutResource: Int,
    private val tab: NavTab,
    private val subTitle: Int? = null,
) : Activity() {
    protected lateinit var deckhand: DeckhandApplication
        private set
    protected val controller: DeckhandController
        get() = deckhand.controller

    private var statusText: TextView? = null
    private var pendingConfirmation: String? = null
    private var confirmationDialog: AlertDialog? = null

    /** Called after the layout is ready. Not called when there is no paired PC. */
    protected abstract fun onScreenCreated(savedInstanceState: Bundle?)

    protected abstract fun onScreenStarted()

    protected abstract fun onScreenStopped()

    /** Describes a pending confirmation, or returns null when its action no longer applies. */
    protected open fun confirmationFor(key: String): Confirmation? = null

    protected open fun onConfirmed(key: String) = Unit

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        deckhand = application as DeckhandApplication
        if (controller.currentSession() == null) {
            openPairing()
            return
        }
        pendingConfirmation = savedInstanceState?.getString(KEY_PENDING_CONFIRMATION)

        setContentView(layoutResource)
        UiUtils.applyEdgeToEdge(this, findViewById(R.id.root))
        findViewById<TextView>(R.id.screen_title).setText(subTitle ?: tab.titleResource)
        val headerButton = findViewById<Button>(R.id.connection_button)
        if (subTitle != null) headerButton.setText(R.string.action_back)
        headerButton.setOnClickListener {
            if (subTitle != null) finish() else startActivity(Intent(this, AddressActivity::class.java))
        }
        statusText = findViewById(R.id.status_text)
        if (subTitle == null) setUpNavigation()
        onScreenCreated(savedInstanceState)
    }

    private fun setUpNavigation() {
        for (target in NavTab.entries) {
            val button = findViewById<View>(target.buttonId)
            button.isSelected = target == tab
            button.setOnClickListener { navigateTo(target) }
        }
    }

    override fun onStart() {
        super.onStart()
        val session = controller.currentSession()
        if (session == null) {
            openPairing()
            return
        }
        // Created before pairing existed and never laid out; start over.
        if (statusText == null) {
            recreate()
            return
        }
        findViewById<TextView>(R.id.address_text).text = session.address.baseUrl
        updateMonitorAlert()
        onScreenStarted()
    }

    override fun onStop() {
        if (statusText != null) onScreenStopped()
        dismissConfirmationDialog()
        super.onStop()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putString(KEY_PENDING_CONFIRMATION, pendingConfirmation)
    }

    /** Marks the Monitor tab if the last reading had an alert. It does not poll from other screens. */
    protected fun updateMonitorAlert() {
        if (subTitle != null) return
        val state = deckhand.monitor.value
        val alerting = state != null && state.alertLevel != AlertLevel.NORMAL
        val button = findViewById<TextView>(R.id.nav_monitor)
        button.isActivated = alerting
        button.setText(if (alerting) R.string.nav_monitor_alert else R.string.nav_monitor)
    }

    protected fun showBanner(message: String?, isError: Boolean) {
        val banner = statusText ?: return
        banner.visibility = if (message == null) View.GONE else View.VISIBLE
        if (message == null) return
        banner.text = message
        banner.setBackgroundResource(if (isError) R.drawable.bg_banner_error else R.drawable.bg_banner_info)
        banner.setTextColor(getColor(if (isError) R.color.error else R.color.text_primary))
    }

    protected fun requestConfirmation(key: String) {
        pendingConfirmation = key
        syncConfirmation()
    }

    /** Call after each render: shows the pending dialog, or drops it when the action no longer applies. */
    protected fun syncConfirmation() {
        val key = pendingConfirmation ?: return
        val confirmation = confirmationFor(key)
        if (confirmation == null) {
            pendingConfirmation = null
            dismissConfirmationDialog()
            return
        }
        if (confirmationDialog != null) return
        val dialog = AlertDialog.Builder(this, R.style.Theme_Deckhand_Dialog)
            .setTitle(confirmation.title)
            .setMessage(confirmation.message)
            .setNegativeButton(R.string.action_cancel) { _, _ -> finishConfirmation() }
            .setPositiveButton(confirmation.positiveLabel) { _, _ ->
                finishConfirmation()
                onConfirmed(key)
            }
            .setOnCancelListener { finishConfirmation() }
            .create()
        confirmationDialog = dialog
        dialog.show()
    }

    private fun finishConfirmation() {
        pendingConfirmation = null
        confirmationDialog = null
    }

    /** Closes the window but keeps the pending key, so rotation can show the dialog again. */
    private fun dismissConfirmationDialog() {
        confirmationDialog?.dismiss()
        confirmationDialog = null
    }

    @Suppress("DEPRECATION")
    private fun navigateTo(target: NavTab) {
        if (target == tab) return
        if (target != NavTab.DECK) startActivity(Intent(this, target.activity))
        if (tab != NavTab.DECK) finish()
        overridePendingTransition(0, 0)
    }

    private fun openPairing() {
        if (isFinishing) return
        startActivity(Intent(this, PairingActivity::class.java))
        finish()
    }

    companion object {
        private const val KEY_PENDING_CONFIRMATION = "pending_confirmation"
    }
}
