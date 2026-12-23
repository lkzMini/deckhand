package com.deckhand.app

import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.GridView
import android.widget.TextView
import com.deckhand.app.core.DeckCommand
import com.deckhand.app.core.DeckTiles
import com.deckhand.app.core.ObsConnection

/** The OBS deck: a grid of live tiles. */
class MainActivity : TileActivity(R.layout.activity_deck, NavTab.DECK) {
    private lateinit var adapter: TileAdapter
    private lateinit var grid: GridView
    private lateinit var emptyPanel: View
    private lateinit var emptyText: TextView
    private lateinit var emptyButton: Button
    private lateinit var streamModeButton: Button

    private val obs get() = deckhand.obs
    private val onChanged: () -> Unit = { render() }

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        grid = findViewById(R.id.tile_grid)
        emptyPanel = findViewById(R.id.empty_panel)
        emptyText = findViewById(R.id.empty_text)
        emptyButton = findViewById(R.id.empty_button)
        streamModeButton = findViewById(R.id.empty_secondary_button)
        streamModeButton.setOnClickListener { onTileTapped(DeckTiles.KEY_STREAM_MODE) }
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
            adapter.submit(DeckTiles.build(studio, deck.streamMode, obs.busyKeys, live = !obs.stale))
            grid.visibility = View.VISIBLE
            emptyPanel.visibility = View.GONE
        } else {
            grid.visibility = View.GONE
            emptyPanel.visibility = View.VISIBLE
            streamModeButton.visibility = if (currentCommand(DeckTiles.KEY_STREAM_MODE) == null) View.GONE else View.VISIBLE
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
            failure != null || deck == null -> showBanner(null, isError = false)
            else -> showBanner(
                DeckTiles.streamModeNotice(deck.streamMode) ?: studio?.let { DeckTiles.notice(it) },
                isError = deck.streamMode.failed,
            )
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

    override fun currentCommand(key: String): DeckCommand? {
        val deck = obs.value ?: return null
        if (obs.stale || key in obs.busyKeys) return null
        return DeckTiles.command(deck, key)
    }

    override fun send(command: DeckCommand, body: String?) = obs.command(command.key, command.path, body)

    companion object {
        private const val KEY_LAUNCH = "launch"
    }
}
