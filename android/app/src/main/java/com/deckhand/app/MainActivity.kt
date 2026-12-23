package com.deckhand.app

import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.GridView
import android.widget.TextView
import com.deckhand.app.core.ApiCodec
import com.deckhand.app.core.Confirmation
import com.deckhand.app.core.DeckCommand
import com.deckhand.app.core.DeckTiles
import com.deckhand.app.core.ObsConnection

/** The OBS deck: a grid of live tiles. */
class MainActivity : ScreenActivity(R.layout.activity_deck, NavTab.DECK) {
    private lateinit var adapter: TileAdapter
    private lateinit var grid: GridView
    private lateinit var emptyPanel: View
    private lateinit var emptyText: TextView
    private lateinit var emptyButton: Button

    private val obs get() = deckhand.obs
    private val onChanged: () -> Unit = { render() }

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        grid = findViewById(R.id.tile_grid)
        emptyPanel = findViewById(R.id.empty_panel)
        emptyText = findViewById(R.id.empty_text)
        emptyButton = findViewById(R.id.empty_button)
        adapter = TileAdapter(this)
        grid.adapter = adapter
        grid.setOnItemClickListener { _, _, position, _ -> onTileTapped(adapter.getItem(position).key) }
    }

    override fun onScreenStarted() = obs.attach(onChanged)

    override fun onScreenStopped() = obs.detach(onChanged)

    private fun render() {
        val deck = obs.value
        val studio = deck?.studio
        val failure = obs.failure

        if (studio != null) {
            adapter.submit(DeckTiles.build(studio, obs.busyKeys, live = !obs.stale))
            grid.visibility = View.VISIBLE
            emptyPanel.visibility = View.GONE
        } else {
            grid.visibility = View.GONE
            emptyPanel.visibility = View.VISIBLE
            when {
                failure != null -> showEmpty(failure.message, R.string.action_retry) { obs.refresh() }
                deck == null -> showEmpty(getString(R.string.deck_loading), null) {}
                deck.connection == ObsConnection.NOT_RUNNING ->
                    showEmpty(DeckTiles.connectionMessage(deck.connection), R.string.action_launch_obs) { launchObs() }
                else -> showEmpty(DeckTiles.connectionMessage(deck.connection), R.string.action_retry) { obs.refresh() }
            }
        }

        when {
            obs.message != null -> showBanner(obs.message, obs.messageIsError)
            studio != null && failure != null -> showBanner(failure.message, isError = true)
            studio != null -> showBanner(DeckTiles.notice(studio), isError = false)
            else -> showBanner(null, isError = false)
        }
        syncConfirmation()
    }

    private fun showEmpty(message: String, buttonResource: Int?, onClick: () -> Unit) {
        emptyText.text = message
        emptyButton.visibility = if (buttonResource == null) View.GONE else View.VISIBLE
        if (buttonResource != null) emptyButton.setText(buttonResource)
        emptyButton.isEnabled = KEY_LAUNCH !in obs.busyKeys
        emptyButton.setOnClickListener { onClick() }
    }

    private fun launchObs() = obs.command(
        KEY_LAUNCH,
        "/api/apps/obs/launch",
        successMessage = getString(R.string.deck_obs_starting),
        parsesState = false,
    )

    private fun onTileTapped(key: String) {
        val command = currentCommand(key) ?: return
        if (command.confirmation != null) requestConfirmation(command.identity) else send(command)
    }

    /** Null when the tile no longer applies or the state on screen is not live. */
    private fun currentCommand(key: String): DeckCommand? {
        val studio = obs.value?.studio ?: return null
        if (obs.stale || key in obs.busyKeys) return null
        return DeckTiles.command(studio, key)
    }

    private fun send(command: DeckCommand) {
        val body = if (command.confirmation != null) ApiCodec.confirmedBody() else null
        obs.command(command.key, command.path, body)
    }

    override fun confirmationFor(key: String): Confirmation? = commandFor(key)?.confirmation

    override fun onConfirmed(key: String) {
        commandFor(key)?.let { send(it) }
    }

    /**
     * Pending confirmations carry the action as well as the tile: "stop stream" must never turn into
     * "start stream" because the state changed while the dialog was open.
     */
    private fun commandFor(identity: String): DeckCommand? =
        currentCommand(identity.substringBefore('|'))?.takeIf { it.identity == identity }

    private val DeckCommand.identity: String
        get() = "$key|$path"

    companion object {
        private const val KEY_LAUNCH = "launch"
    }
}
