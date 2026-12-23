package com.deckhand.app

import android.os.Bundle
import android.view.View
import com.deckhand.app.core.DeckCommand
import com.deckhand.app.core.PcState
import com.deckhand.app.core.PcTiles

/** What the PC tab and its Power screen share: live state, cancel, banner and fixed commands. */
abstract class PcScreen(layoutResource: Int, subTitle: Int? = null) :
    TileActivity(layoutResource, NavTab.PC, subTitle) {
    protected val pc get() = deckhand.pc
    private val onChanged: () -> Unit = { render() }
    private lateinit var cancelPowerButton: View

    protected abstract fun renderState(state: PcState?)

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        cancelPowerButton = findViewById(R.id.cancel_power_button)
        cancelPowerButton.setOnClickListener { pc.command(PcTiles.KEY_CANCEL_POWER, PcTiles.CANCEL_POWER_PATH) }
    }

    override fun onScreenStarted() = pc.attach(onChanged)

    override fun onScreenStopped() = pc.detach(onChanged)

    override fun currentCommand(key: String): DeckCommand? {
        val state = pc.value ?: return null
        if (pc.stale || key in pc.busyKeys) return null
        return PcTiles.command(state, key)
    }

    override fun send(command: DeckCommand, body: String?) = pc.command(command.key, command.path, body)

    /** A control that does nothing right now looks and behaves disabled. */
    protected fun setUsable(view: View, usable: Boolean) {
        view.isEnabled = usable
        view.alpha = if (usable) 1f else DISABLED_ALPHA
    }

    private fun render() {
        val state = pc.value
        val failure = pc.failure
        cancelPowerButton.visibility = if (state?.pendingPower == null) View.GONE else View.VISIBLE
        cancelPowerButton.isEnabled = PcTiles.KEY_CANCEL_POWER !in pc.busyKeys
        renderState(state)
        when {
            failure != null -> showChip(R.string.chip_offline, R.color.danger)
            state != null -> showChip(R.string.chip_connected)
            else -> showChip(null)
        }
        when {
            state == null -> showBanner(null, isError = false)
            state.pendingPower != null && failure == null -> showBanner(PcTiles.notice(state), isError = false)
            pc.message != null -> showBanner(pc.message, pc.messageIsError)
            failure != null -> showBanner(failure.message, isError = true)
            else -> showBanner(PcTiles.notice(state), isError = true)
        }
        syncConfirmation()
    }

    private companion object {
        const val DISABLED_ALPHA = 0.55f
    }
}
