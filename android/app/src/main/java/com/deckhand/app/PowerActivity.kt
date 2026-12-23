package com.deckhand.app

import android.os.Bundle
import android.view.View
import com.deckhand.app.core.PcState

/** Sleep, restart and shut down, away from accidental taps. Each asks before it does anything. */
class PowerActivity : PcScreen(R.layout.activity_power, subTitle = R.string.pc_power) {
    override fun onScreenCreated(savedInstanceState: Bundle?) {
        super.onScreenCreated(savedInstanceState)
        for ((id, key) in commands) findViewById<View>(id).setOnClickListener { onTileTapped(key) }
    }

    override fun renderState(state: PcState?) {
        for ((id, key) in commands) setUsable(findViewById(id), currentCommand(key) != null)
    }

    private companion object {
        val commands = listOf(
            R.id.sleep to "power:sleep",
            R.id.restart to "power:restart",
            R.id.shut_down to "power:shutdown",
        )
    }
}
