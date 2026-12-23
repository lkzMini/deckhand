package com.deckhand.app

import android.app.Activity
import android.os.Build
import android.view.View
import android.view.WindowInsets

object UiUtils {
    /**
     * Android 15 (targetSdk 35) draws edge-to-edge. Apply system bar and IME insets as padding on
     * API 30+; API 25-29 keep the normal decor fit so the baseline layout is unaffected.
     */
    @Suppress("DEPRECATION")
    fun applyEdgeToEdge(activity: Activity, root: View) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val baseLeft = root.paddingLeft
            val baseTop = root.paddingTop
            val baseRight = root.paddingRight
            val baseBottom = root.paddingBottom
            activity.window.setDecorFitsSystemWindows(false)
            root.setOnApplyWindowInsetsListener { view, insets ->
                val bars = insets.getInsets(
                    WindowInsets.Type.systemBars() or
                        WindowInsets.Type.displayCutout() or
                        WindowInsets.Type.ime(),
                )
                view.setPadding(
                    baseLeft + bars.left,
                    baseTop + bars.top,
                    baseRight + bars.right,
                    baseBottom + bars.bottom,
                )
                insets
            }
            root.requestApplyInsets()
        }
    }
}
