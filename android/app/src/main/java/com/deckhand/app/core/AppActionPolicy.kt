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
        AppAction.FORCE_CLOSE -> Texts.get("app_action_policy.confirm_force_close")
        else -> Texts.get("app_action_policy.confirm_close")
    }

    fun confirmationMessage(app: AppItem, action: AppAction): String? = when {
        !requiresConfirmation(app, action) -> null
        action == AppAction.FORCE_CLOSE ->
            Texts.get("app_action_policy.force_close_unsaved_work_will_be", app.name)
        app.id == "obs" ->
            Texts.get("app_action_policy.close_the_pc_refuses_if_obs", app.name)
        else ->
            Texts.get("app_action_policy.close_it_will_be_asked_to", app.name)
    }

    fun confirmationPositiveLabel(action: AppAction): String = when (action) {
        AppAction.FORCE_CLOSE -> Texts.get("app_action_policy.force_close")
        else -> Texts.get("app_action_policy.close")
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
            "started" -> Texts.get("app_action_policy.launched", appName)
            "broughtToFront" -> Texts.get("app_action_policy.brought_to_the_front", appName)
            "alreadyRunning" -> Texts.get("app_action_policy.is_already_running_no_second_instance", appName)
            else -> "$appName: $outcome"
        }
        AppAction.CLOSE -> when (outcome) {
            "closed" -> Texts.get("app_action_policy.closed", appName)
            "runningInTray" -> Texts.get("app_action_policy.is_still_running_in_the_tray", appName)
            "stillRunning" -> Texts.get("app_action_policy.did_not_close_within_a_few", appName)
            "alreadyStopped" -> Texts.get("app_action_policy.was_already_stopped", appName)
            else -> "$appName: $outcome"
        }
        AppAction.FORCE_CLOSE -> when (outcome) {
            "forceClosed" -> Texts.get("app_action_policy.force_closed", appName)
            "alreadyStopped" -> Texts.get("app_action_policy.was_already_stopped", appName)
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
