package com.deckhand.app

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.os.Bundle
import android.view.View
import android.widget.ImageView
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
        val settings = findViewById<View>(R.id.settings_button)
        settings.setOnClickListener { openConnection() }
        if (subTitle != null) {
            settings.visibility = View.GONE
            val back = findViewById<View>(R.id.back_button)
            back.visibility = View.VISIBLE
            back.setOnClickListener { finish() }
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

    protected fun openConnection() = startActivity(Intent(this, AddressActivity::class.java))

    /** The state of the connection next to the title; hidden when [text] is null. */
    /** A width that fits text must grow with the text size the user chose. */
    protected fun scaledWithText(pixels: Int): Int =
        (pixels * resources.configuration.fontScale.coerceAtLeast(1f)).toInt()

    protected fun showChip(text: Int?, color: Int = R.color.ok) {
        val chip = findViewById<TextView>(R.id.connection_chip)
        chip.visibility = if (text == null) View.GONE else View.VISIBLE
        if (text == null) return
        chip.setText(text)
        chip.setTextColor(getColor(color))
    }

    /** The shared empty, loading and error panel. Null actions hide their button. */
    protected fun showEmpty(
        icon: Int,
        title: String?,
        message: String,
        primary: Pair<Int, () -> Unit>? = null,
        secondary: Pair<Int, () -> Unit>? = null,
    ) {
        findViewById<View>(R.id.empty_panel).visibility = View.VISIBLE
        findViewById<ImageView>(R.id.empty_icon).setImageResource(icon)
        val heading = findViewById<TextView>(R.id.empty_title)
        heading.visibility = if (title == null) View.GONE else View.VISIBLE
        heading.text = title
        findViewById<TextView>(R.id.empty_text).text = message
        bindEmptyButton(R.id.empty_button, primary)
        bindEmptyButton(R.id.empty_secondary_button, secondary)
    }

    protected fun hideEmpty() {
        findViewById<View>(R.id.empty_panel).visibility = View.GONE
    }

    private fun bindEmptyButton(id: Int, action: Pair<Int, () -> Unit>?) {
        val button = findViewById<TextView>(id)
        button.visibility = if (action == null) View.GONE else View.VISIBLE
        if (action == null) return
        button.setText(action.first)
        button.setOnClickListener { action.second() }
    }

    protected fun showBanner(message: String?, isError: Boolean) {
        val banner = statusText ?: return
        banner.visibility = if (message == null) View.GONE else View.VISIBLE
        if (message == null) return
        banner.text = message
        // The one-line header of landscape screens can cut a long message; a tap shows all of it.
        banner.setOnClickListener {
            val layout = banner.layout ?: return@setOnClickListener
            if (layout.getEllipsisCount(layout.lineCount - 1) == 0) return@setOnClickListener
            AlertDialog.Builder(this, R.style.Theme_Deckhand_Dialog)
                .setMessage(banner.text)
                .setPositiveButton(R.string.action_done, null)
                .show()
        }
        banner.setBackgroundResource(if (isError) R.drawable.bg_banner_error else R.drawable.bg_banner_info)
        banner.setTextColor(getColor(if (isError) R.color.warning else R.color.text_primary))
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
