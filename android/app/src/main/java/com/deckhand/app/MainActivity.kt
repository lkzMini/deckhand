package com.deckhand.app

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.GridView
import android.widget.ListView
import android.widget.ProgressBar
import android.widget.TextView
import com.deckhand.app.core.AppAction
import com.deckhand.app.core.AppActionPolicy
import com.deckhand.app.core.AppItem
import com.deckhand.app.platform.AppListLoadState
import com.deckhand.app.platform.ControllerListener
import com.deckhand.app.platform.DeckhandController
import com.deckhand.app.platform.MainSnapshot

class MainActivity : Activity(), ControllerListener {
    private data class PendingConfirmation(val appId: String, val action: AppAction)

    private lateinit var controller: DeckhandController
    private lateinit var adapter: AppsAdapter
    private lateinit var addressText: TextView
    private lateinit var statusText: TextView
    private lateinit var emptyText: TextView
    private lateinit var loadingIndicator: ProgressBar
    private lateinit var refreshButton: Button
    private lateinit var editAddressButton: Button
    private lateinit var repairButton: Button
    private lateinit var appsList: View

    private var pendingConfirmation: PendingConfirmation? = null
    private var confirmationDialog: AlertDialog? = null
    private var routedToPairing = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        controller = (application as DeckhandApplication).controller
        if (controller.currentSession() == null) {
            routeToPairing()
            return
        }

        if (savedInstanceState != null) {
            val pendingId = savedInstanceState.getString(KEY_PENDING_APP_ID)
            val pendingAction = savedInstanceState.getString(KEY_PENDING_ACTION)
            if (pendingId != null && pendingAction != null) {
                val action = enumValues<AppAction>().firstOrNull { it.name == pendingAction }
                if (action != null) pendingConfirmation = PendingConfirmation(pendingId, action)
            }
        }

        setContentView(R.layout.activity_main)
        UiUtils.applyEdgeToEdge(this, findViewById(R.id.root))

        addressText = findViewById(R.id.address_text)
        statusText = findViewById(R.id.status_text)
        emptyText = findViewById(R.id.empty_text)
        loadingIndicator = findViewById(R.id.loading_indicator)
        refreshButton = findViewById(R.id.refresh_button)
        editAddressButton = findViewById(R.id.edit_address_button)
        repairButton = findViewById(R.id.repair_button)
        appsList = findViewById(R.id.apps_list)

        adapter = AppsAdapter(this, object : AppsAdapter.Listener {
            override fun onActionRequested(app: AppItem, action: AppAction) {
                requestAction(app, action)
            }
        })
        when (val list = appsList) {
            is ListView -> list.adapter = adapter
            is GridView -> list.adapter = adapter
        }

        refreshButton.setOnClickListener { controller.refreshApps() }
        editAddressButton.setOnClickListener {
            startActivity(Intent(this, AddressActivity::class.java))
        }
        repairButton.setOnClickListener {
            controller.prepareFreshPairing()
            startActivity(Intent(this, PairingActivity::class.java))
        }
    }

    override fun onStart() {
        super.onStart()
        if (controller.currentSession() == null) {
            routeToPairing()
            return
        }
        controller.addListener(this)
        render()
        controller.ensureAppsLoaded()
    }

    override fun onStop() {
        controller.removeListener(this)
        dismissConfirmationDialog()
        super.onStop()
    }

    override fun onDestroy() {
        dismissConfirmationDialog()
        super.onDestroy()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        val pending = pendingConfirmation
        if (pending != null) {
            outState.putString(KEY_PENDING_APP_ID, pending.appId)
            outState.putString(KEY_PENDING_ACTION, pending.action.name)
        }
    }

    override fun onMainChanged() {
        render()
    }

    private fun routeToPairing() {
        if (routedToPairing) return
        routedToPairing = true
        startActivity(Intent(this, PairingActivity::class.java))
        finish()
    }

    private fun render() {
        val snapshot = controller.mainSnapshot()
        val session = snapshot.session
        if (session == null) {
            if (!isFinishing) routeToPairing()
            return
        }

        addressText.text = session.address.baseUrl
        adapter.submit(snapshot.apps, snapshot.busyAppIds)

        val loading = snapshot.loadState == AppListLoadState.LOADING
        val anyBusy = snapshot.busyAppIds.isNotEmpty()
        loadingIndicator.visibility = if (loading) View.VISIBLE else View.GONE
        refreshButton.isEnabled = !loading
        editAddressButton.isEnabled = !loading && !anyBusy
        repairButton.isEnabled = !loading && !anyBusy

        val message = snapshot.statusMessage
        if (message != null) {
            statusText.visibility = View.VISIBLE
            statusText.text = message
            if (snapshot.statusIsError) {
                statusText.setBackgroundResource(R.drawable.bg_banner_error)
                statusText.setTextColor(getColor(R.color.error))
            } else {
                statusText.setBackgroundResource(R.drawable.bg_banner_info)
                statusText.setTextColor(getColor(R.color.text_primary))
            }
        } else {
            statusText.visibility = View.GONE
        }

        if (snapshot.apps.isEmpty()) {
            appsList.visibility = View.GONE
            emptyText.visibility = View.VISIBLE
            val emptyResource = when (snapshot.loadState) {
                AppListLoadState.NOT_LOADED -> R.string.main_empty_not_loaded
                AppListLoadState.LOADING -> R.string.main_loading
                AppListLoadState.LOADED -> R.string.main_empty_loaded
                AppListLoadState.FAILED -> R.string.main_empty_failed
            }
            emptyText.setText(emptyResource)
        } else {
            appsList.visibility = View.VISIBLE
            emptyText.visibility = View.GONE
        }

        ensureConfirmationDialog(snapshot)
    }

    private fun requestAction(app: AppItem, action: AppAction) {
        if (action == AppAction.FORCE_CLOSE && !AppActionPolicy.canOfferForceClose(app)) return
        if (!AppActionPolicy.canInvoke(app, action)) return
        if (AppActionPolicy.requiresConfirmation(app, action)) {
            val message = AppActionPolicy.confirmationMessage(app, action)
            if (message != null) {
                pendingConfirmation = PendingConfirmation(app.id, action)
                ensureConfirmationDialog(controller.mainSnapshot())
                return
            }
        }
        controller.performAction(app.id, action)
    }

    private fun ensureConfirmationDialog(snapshot: MainSnapshot) {
        val pending = pendingConfirmation ?: return
        val app = snapshot.apps.firstOrNull { it.id == pending.appId }
        val stillAllowed = app != null &&
            pending.appId !in snapshot.busyAppIds &&
            AppActionPolicy.canInvoke(app, pending.action) &&
            (pending.action != AppAction.FORCE_CLOSE || AppActionPolicy.canOfferForceClose(app))
        if (!stillAllowed) {
            pendingConfirmation = null
            dismissConfirmationDialog()
            return
        }
        if (confirmationDialog?.isShowing == true) return

        val message = AppActionPolicy.confirmationMessage(app, pending.action)
        if (message == null) {
            pendingConfirmation = null
            controller.performAction(app.id, pending.action)
            return
        }

        val dialog = AlertDialog.Builder(this, R.style.Theme_Deckhand_Dialog)
            .setTitle(AppActionPolicy.confirmationTitle(pending.action))
            .setMessage(message)
            .setNegativeButton(R.string.action_cancel) { _, _ ->
                pendingConfirmation = null
                confirmationDialog = null
            }
            .setPositiveButton(AppActionPolicy.confirmationPositiveLabel(pending.action)) { _, _ ->
                val actionToRun = pending.action
                pendingConfirmation = null
                confirmationDialog = null
                controller.performAction(app.id, actionToRun)
            }
            .setOnCancelListener {
                pendingConfirmation = null
                confirmationDialog = null
            }
            .create()
        dialog.setOnDismissListener {
            if (confirmationDialog === dialog) confirmationDialog = null
        }
        confirmationDialog = dialog
        dialog.show()
    }

    /** Dismisses the window without clearing pendingConfirmation so rotation can restore it. */
    private fun dismissConfirmationDialog() {
        val dialog = confirmationDialog
        confirmationDialog = null
        dialog?.dismiss()
    }

    companion object {
        private const val KEY_PENDING_APP_ID = "pending_app_id"
        private const val KEY_PENDING_ACTION = "pending_action"
    }
}
