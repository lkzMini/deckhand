package com.deckhand.app

import android.app.Dialog
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.Window
import android.widget.Button
import android.widget.GridView
import android.widget.TextView
import com.deckhand.app.core.AppAction
import com.deckhand.app.core.AppActionPolicy
import com.deckhand.app.core.AppItem
import com.deckhand.app.core.Confirmation
import com.deckhand.app.platform.AppListLoadState
import com.deckhand.app.platform.ControllerListener

/**
 * The apps chosen on the PC, as icons: tap to open, hold for more. The list is read each time the
 * screen is opened, so that changes made on the PC show up; it is never polled.
 */
class AppsActivity : ScreenActivity(R.layout.activity_apps, NavTab.APPS), ControllerListener {
    private lateinit var adapter: AppsAdapter
    private lateinit var loadingIndicator: View
    private lateinit var appsGrid: GridView
    /** Landscape layouts have no room for the hint. */
    private var hint: View? = null
    private lateinit var refreshButton: View
    private var sheet: Dialog? = null

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        loadingIndicator = findViewById(R.id.loading_indicator)
        appsGrid = findViewById(R.id.apps_grid)
        hint = findViewById(R.id.apps_hint)
        // Always reachable: an outdated list must be reloadable even when it is not empty.
        refreshButton = findViewById(R.id.refresh_button)
        refreshButton.visibility = View.VISIBLE
        refreshButton.setOnClickListener { controller.refreshApps() }
        adapter = AppsAdapter(this, deckhand.icons)
        appsGrid.adapter = adapter
        appsGrid.columnWidth = scaledWithText((APP_COLUMN_DP * resources.displayMetrics.density).toInt())
        appsGrid.setOnItemClickListener { _, _, position, _ -> requestAction(adapter.getItem(position), AppAction.LAUNCH) }
        appsGrid.setOnItemLongClickListener { _, _, position, _ ->
            showSheet(adapter.getItem(position))
            true
        }
        // A rotation keeps the list; a failed load is not retried by it.
        if (savedInstanceState == null) controller.refreshApps()
    }

    override fun onRestart() {
        super.onRestart()
        controller.refreshApps()
    }

    override fun onScreenStarted() {
        controller.addListener(this)
        render()
        controller.ensureAppsLoaded()
    }

    override fun onScreenStopped() {
        controller.removeListener(this)
        sheet?.dismiss()
        sheet = null
    }

    override fun onMainChanged() = render()

    private fun render() {
        val snapshot = controller.mainSnapshot()
        // OBS has its own tab.
        val apps = snapshot.apps.filter { it.kind != AppItem.KIND_OBS }
        adapter.submit(apps, snapshot.busyAppIds)

        val loading = snapshot.loadState == AppListLoadState.LOADING
        loadingIndicator.visibility = if (loading) View.VISIBLE else View.INVISIBLE
        refreshButton.isEnabled = !loading
        showBanner(snapshot.statusMessage, snapshot.statusIsError)
        when (snapshot.loadState) {
            AppListLoadState.LOADED -> showChip(R.string.chip_connected)
            AppListLoadState.FAILED -> showChip(R.string.chip_offline, R.color.off)
            else -> showChip(null)
        }

        val empty = apps.isEmpty()
        appsGrid.visibility = if (empty) View.GONE else View.VISIBLE
        hint?.visibility = if (empty) View.GONE else View.VISIBLE
        val refresh = R.string.action_refresh to { controller.refreshApps() }
        when {
            !empty -> hideEmpty()
            snapshot.loadState == AppListLoadState.LOADED -> showEmpty(
                R.drawable.ic_apps,
                getString(R.string.apps_empty_title),
                getString(R.string.main_empty_loaded),
                refresh,
            )
            snapshot.loadState == AppListLoadState.FAILED -> showEmpty(
                R.drawable.ic_warning,
                getString(R.string.offline_title),
                getString(R.string.offline_text),
                R.string.action_retry to { controller.refreshApps() },
                R.string.action_connection_settings to { openConnection() },
            )
            else -> showEmpty(R.drawable.ic_apps, null, getString(R.string.main_loading))
        }
        syncConfirmation()
    }

    private fun showSheet(app: AppItem) {
        sheet?.dismiss()
        val dialog = Dialog(this, R.style.Theme_Deckhand_Dialog)
        dialog.requestWindowFeature(Window.FEATURE_NO_TITLE)
        dialog.setContentView(R.layout.dialog_app)
        dialog.findViewById<TextView>(R.id.sheet_title).text = app.name
        dialog.findViewById<TextView>(R.id.sheet_status).apply {
            visibility = if (app.launchOnly) View.GONE else View.VISIBLE
            setText(if (app.running) R.string.app_running else R.string.app_not_running)
            setTextColor(getColor(if (app.running) R.color.ok else R.color.off))
        }

        fun bind(id: Int, action: AppAction, visible: Boolean) {
            val button = dialog.findViewById<Button>(id)
            button.visibility = if (visible) View.VISIBLE else View.GONE
            button.setOnClickListener {
                dialog.dismiss()
                requestAction(app, action)
            }
        }
        dialog.findViewById<Button>(R.id.sheet_open)
            .setText(if (app.running) R.string.app_bring_to_front else R.string.app_open)
        bind(R.id.sheet_open, AppAction.LAUNCH, true)
        bind(R.id.sheet_close, AppAction.CLOSE, !app.launchOnly && AppActionPolicy.canInvoke(app, AppAction.CLOSE))
        bind(R.id.sheet_force, AppAction.FORCE_CLOSE, AppActionPolicy.canInvoke(app, AppAction.FORCE_CLOSE))

        dialog.window?.apply {
            setGravity(Gravity.BOTTOM)
            setBackgroundDrawableResource(android.R.color.transparent)
        }
        sheet = dialog
        dialog.show()
        dialog.window?.setLayout(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
    }

    private fun requestAction(app: AppItem, action: AppAction) {
        val busy = app.id in controller.mainSnapshot().busyAppIds
        if (busy || !AppActionPolicy.canInvoke(app, action)) return
        if (AppActionPolicy.requiresConfirmation(app, action)) {
            requestConfirmation("${action.name}:${app.id}")
        } else {
            controller.performAction(app.id, action)
        }
    }

    override fun confirmationFor(key: String): Confirmation? {
        val (app, action) = parseKey(key) ?: return null
        val message = AppActionPolicy.confirmationMessage(app, action) ?: return null
        return Confirmation(
            AppActionPolicy.confirmationTitle(action),
            message,
            AppActionPolicy.confirmationPositiveLabel(action),
        )
    }

    override fun onConfirmed(key: String) {
        val (app, action) = parseKey(key) ?: return
        controller.performAction(app.id, action)
    }

    private fun parseKey(key: String): Pair<AppItem, AppAction>? {
        val snapshot = controller.mainSnapshot()
        val action = AppAction.entries.firstOrNull { it.name == key.substringBefore(':') } ?: return null
        val app = snapshot.apps.firstOrNull { it.id == key.substringAfter(':') } ?: return null
        if (app.id in snapshot.busyAppIds || !AppActionPolicy.canInvoke(app, action)) return null
        return app to action
    }

    private companion object {
        const val APP_COLUMN_DP = 76
    }
}
