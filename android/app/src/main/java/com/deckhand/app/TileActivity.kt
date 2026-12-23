package com.deckhand.app

import com.deckhand.app.core.ApiCodec
import com.deckhand.app.core.Confirmation
import com.deckhand.app.core.DeckCommand

/** A screen whose tiles send one fixed command each, some of them after a confirmation. */
abstract class TileActivity(layoutResource: Int, tab: NavTab, subTitle: Int? = null) :
    ScreenActivity(layoutResource, tab, subTitle) {
    /** Null when the tile no longer applies or the state on screen is not live. */
    protected abstract fun currentCommand(key: String): DeckCommand?

    protected abstract fun send(command: DeckCommand, body: String?)

    protected fun onTileTapped(key: String) {
        val command = currentCommand(key) ?: return
        if (command.confirmation != null) requestConfirmation(command.identity) else send(command, null)
    }

    override fun confirmationFor(key: String): Confirmation? = commandFor(key)?.confirmation

    override fun onConfirmed(key: String) {
        commandFor(key)?.let { send(it, ApiCodec.confirmedBody()) }
    }

    /**
     * Pending confirmations carry the action as well as the tile: "stop stream" must never turn into
     * "start stream" because the state changed while the dialog was open.
     */
    private fun commandFor(identity: String): DeckCommand? =
        currentCommand(identity.substringBefore('|'))?.takeIf { it.identity == identity }

    private val DeckCommand.identity: String
        get() = "$key|$path"
}
