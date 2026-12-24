package com.deckhand.app.platform

import android.app.Activity
import android.app.Application
import android.content.Context
import android.os.Bundle
import android.view.WindowManager

/**
 * "Keep screen on", on by default. It is a window flag on every screen of the app, so it only counts
 * while the app is in the foreground and never stops the user from locking the phone. It is stored
 * apart from the pairing data, so pairing again does not reset it.
 */
class KeepScreenOn(application: Application) : Application.ActivityLifecycleCallbacks {
    private val preferences = application.getSharedPreferences("deckhand_settings", Context.MODE_PRIVATE)

    var enabled: Boolean
        get() = preferences.getBoolean(KEY, true)
        set(value) = preferences.edit().putBoolean(KEY, value).apply()

    init {
        application.registerActivityLifecycleCallbacks(this)
    }

    fun apply(activity: Activity) {
        if (enabled) {
            activity.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        } else {
            activity.window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }
    }

    override fun onActivityResumed(activity: Activity) = apply(activity)

    override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) = Unit

    override fun onActivityStarted(activity: Activity) = Unit

    override fun onActivityPaused(activity: Activity) = Unit

    override fun onActivityStopped(activity: Activity) = Unit

    override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) = Unit

    override fun onActivityDestroyed(activity: Activity) = Unit

    private companion object {
        const val KEY = "keep_screen_on"
    }
}
