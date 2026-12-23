package com.deckhand.app

import android.os.Bundle
import android.view.View
import android.widget.GridView
import android.widget.TextView
import com.deckhand.app.core.AppAction
import com.deckhand.app.core.AppActionPolicy
import com.deckhand.app.core.AppItem
import com.deckhand.app.core.Confirmation
import com.deckhand.app.platform.AppListLoadState
import com.deckhand.app.platform.ControllerListener

/** The allowlisted apps. Loaded once per visit and on explicit refresh; never polled. */
class AppsActivity : ScreenActivity(R.layout.activity_apps, NavTab.APPS), ControllerListener {
    private lateinit var adapter: AppsAdapter
    private lateinit var emptyText: TextView
    private lateinit var loadingIndicator: View
    private lateinit var refreshButton: View
    private lateinit var appsGrid: GridView

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        emptyText = findViewById(R.id.empty_text)
        loadingIndicator = findViewById(R.id.loading_indicator)
        refreshButton = findViewById(R.id.refresh_button)
        appsGrid = findViewById(R.id.apps_grid)
        adapter = AppsAdapter(this, object : AppsAdapter.Listener {
            override fun onActionRequested(app: AppItem, action: AppAction) = requestAction(app, action)
        })
        appsGrid.adapter = adapter
        refreshButton.setOnClickListener { controller.refreshApps() }
    }

    override fun onScreenStarted() {
        controller.addListener(this)
        render()
        controller.ensureAppsLoaded()
    }

    override fun onScreenStopped() = controller.removeListener(this)

    override fun onMainChanged() = render()

    private fun render() {
        val snapshot = controller.mainSnapshot()
        adapter.submit(snapshot.apps, snapshot.busyAppIds)

        val loading = snapshot.loadState == AppListLoadState.LOADING
        loadingIndicator.visibility = if (loading) View.VISIBLE else View.INVISIBLE
        refreshButton.isEnabled = !loading
        showBanner(snapshot.statusMessage, snapshot.statusIsError)

        val empty = snapshot.apps.isEmpty()
        appsGrid.visibility = if (empty) View.GONE else View.VISIBLE
        emptyText.visibility = if (empty) View.VISIBLE else View.GONE
        emptyText.setText(
            when (snapshot.loadState) {
                AppListLoadState.NOT_LOADED -> R.string.main_empty_not_loaded
                AppListLoadState.LOADING -> R.string.main_loading
                AppListLoadState.LOADED -> R.string.main_empty_loaded
                AppListLoadState.FAILED -> R.string.main_empty_failed
            },
        )
        syncConfirmation()
    }

    private fun requestAction(app: AppItem, action: AppAction) {
        if (!AppActionPolicy.canInvoke(app, action)) return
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
}
