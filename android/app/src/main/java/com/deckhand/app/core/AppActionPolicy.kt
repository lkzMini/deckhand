package com.deckhand.app.core

/** UI-independent rules for action availability and confirmation requirements. */
object AppActionPolicy {
    fun canOfferForceClose(app: AppItem): Boolean = app.forceCloseAllowed

    fun canInvoke(app: AppItem, action: AppAction): Boolean = when (action) {
        AppAction.LAUNCH -> true
        AppAction.CLOSE -> app.running
        AppAction.FORCE_CLOSE -> app.forceCloseAllowed && app.running
    }

    fun requiresConfirmation(app: AppItem, action: AppAction): Boolean = when (action) {
        AppAction.LAUNCH -> false
        AppAction.CLOSE -> app.id == "obs" || app.closeBehavior == "gracefulOnly"
        AppAction.FORCE_CLOSE -> true
    }

    fun confirmationTitle(action: AppAction): String = when (action) {
        AppAction.FORCE_CLOSE -> "Confirm force close"
        else -> "Confirm close"
    }

    fun confirmationMessage(app: AppItem, action: AppAction): String? = when {
        !requiresConfirmation(app, action) -> null
        action == AppAction.FORCE_CLOSE ->
            "Force close ${app.name}? Unsaved work will be lost and the app will be terminated immediately."
        app.id == "obs" ->
            "Close ${app.name}? The PC refuses if OBS is recording or streaming, or if its state cannot be checked."
        else ->
            "Close ${app.name}? It will be asked to exit normally and will not be force closed."
    }

    fun confirmationPositiveLabel(action: AppAction): String = when (action) {
        AppAction.FORCE_CLOSE -> "Force close"
        else -> "Close"
    }
}

object AppListLogic {
    fun applyActionResult(apps: List<AppItem>, result: ActionResult): List<AppItem> {
        if (apps.none { it.id == result.id }) return apps
        return apps.map { app ->
            if (app.id == result.id) app.copy(running = result.running) else app
        }
    }

    fun successMessage(appName: String, action: AppAction, outcome: String): String = when (action) {
        AppAction.LAUNCH -> when (outcome) {
            "started" -> "$appName launched."
            "broughtToFront" -> "$appName brought to the front."
            "alreadyRunning" -> "$appName is already running; no second instance was started."
            else -> "$appName: $outcome"
        }
        AppAction.CLOSE -> when (outcome) {
            "closed" -> "$appName closed."
            "runningInTray" -> "$appName is still running in the tray."
            "stillRunning" -> "$appName did not close within a few seconds and is still running."
            "alreadyStopped" -> "$appName was already stopped."
            else -> "$appName: $outcome"
        }
        AppAction.FORCE_CLOSE -> when (outcome) {
            "forceClosed" -> "$appName force closed."
            "alreadyStopped" -> "$appName was already stopped."
            else -> "$appName: $outcome"
        }
    }
}

/** Prevents duplicate network actions for the same app while one is in flight. */
class ActionGate {
    private val inFlight = mutableSetOf<String>()

    fun tryStart(appId: String): Boolean {
        if (appId in inFlight) return false
        inFlight.add(appId)
        return true
    }

    fun finish(appId: String) {
        inFlight.remove(appId)
    }

    fun isBusy(appId: String): Boolean = appId in inFlight

    fun busyIds(): Set<String> = inFlight.toSet()

    fun clear() {
        inFlight.clear()
    }
}
