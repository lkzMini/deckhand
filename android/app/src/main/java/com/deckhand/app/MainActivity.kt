package com.deckhand.app

import android.content.res.ColorStateList
import android.os.Bundle
import android.view.View
import android.view.ViewGroup
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import com.deckhand.app.core.DeckCommand
import com.deckhand.app.core.DeckTile
import com.deckhand.app.core.DeckTiles
import com.deckhand.app.core.ObsConnection
import com.deckhand.app.core.ObsStudio
import com.deckhand.app.core.TileTone

/** Everything about OBS: opening it, streaming, recording, scenes, audio and closing it safely. */
class MainActivity : TileActivity(R.layout.activity_obs, NavTab.DECK) {
    private lateinit var scroll: View
    private lateinit var content: LinearLayout
    private var shown: List<Any?> = emptyList()

    private val obs get() = deckhand.obs
    private val onChanged: () -> Unit = { render() }

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        scroll = findViewById(R.id.deck_scroll)
        content = findViewById(R.id.deck_content)
    }

    override fun onScreenStarted() = obs.attach(onChanged)

    override fun onScreenStopped() = obs.detach(onChanged)

    private fun render() {
        val deck = obs.value
        val studio = deck?.studio
        val failure = obs.failure

        if (studio != null) {
            hideEmpty()
            scroll.visibility = View.VISIBLE
            showDeck(studio, DeckTiles.build(studio, deck.streamMode, obs.busyKeys, live = !obs.stale))
        } else {
            scroll.visibility = View.GONE
            val retry = R.string.action_retry to { obs.refresh() }
            when {
                failure != null -> showEmpty(
                    R.drawable.ic_warning,
                    getString(R.string.offline_title),
                    failure.message,
                    retry,
                    R.string.action_connection_settings to { openConnection() },
                )
                deck == null -> showEmpty(R.drawable.ic_obs, null, getString(R.string.deck_loading))
                deck.connection == ObsConnection.NOT_RUNNING -> showEmpty(
                    R.drawable.ic_obs,
                    getString(R.string.obs_closed_title),
                    getString(R.string.obs_closed_text),
                    R.string.action_launch_obs to { launchObs() },
                    currentCommand(DeckTiles.KEY_STREAM_MODE)?.let {
                        R.string.deck_stream_mode_start to { onTileTapped(DeckTiles.KEY_STREAM_MODE) }
                    },
                )
                else -> showEmpty(
                    R.drawable.ic_warning,
                    getString(R.string.obs_problem_title),
                    DeckTiles.connectionMessage(deck.connection),
                    retry,
                )
            }
        }

        when {
            failure != null -> showChip(R.string.chip_offline, R.color.off)
            deck == null -> showChip(null)
            deck.connection == ObsConnection.CONNECTED -> showChip(R.string.chip_connected)
            deck.connection == ObsConnection.NOT_RUNNING -> showChip(R.string.chip_closed, R.color.off)
            else -> showChip(R.string.chip_setup, R.color.warning)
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

    /** Rebuilt only when something visible changed, which keeps polling cheap on slow phones. */
    private fun showDeck(studio: ObsStudio, tiles: List<DeckTile>) {
        val canClose = currentCommand(DeckTiles.KEY_CLOSE_OBS) != null
        val state = listOf(tiles, canClose, studio.onAir)
        if (state == shown) return
        shown = state
        content.removeAllViews()

        val (scenes, rest) = tiles.partition { it.key.startsWith("scene:") }
        val (audio, output) = rest.partition { it.key.startsWith("input:") }
        section(R.string.obs_section_output, output.isNotEmpty())
        val (big, small) = output.partition { it.key == DeckTiles.KEY_STREAM || it.key == DeckTiles.KEY_RECORD }
        columns(big, R.layout.item_tile_big)
        columns(small, R.layout.item_row)
        section(R.string.obs_section_scenes, scenes.isNotEmpty())
        columns(scenes, R.layout.item_row)
        section(R.string.obs_section_audio, audio.isNotEmpty())
        for (tile in audio) content.addView(tileView(tile, R.layout.item_row, content))
        content.addView(closeButton(canClose))
    }

    private fun section(title: Int, visible: Boolean) {
        if (!visible) return
        val view = layoutInflater.inflate(R.layout.item_section, content, false) as TextView
        view.setText(title)
        content.addView(view)
    }

    private fun columns(tiles: List<DeckTile>, layout: Int) {
        for (pair in tiles.chunked(2)) {
            val row = LinearLayout(this)
            pair.forEachIndexed { index, tile ->
                val view = tileView(tile, layout, row)
                val params = view.layoutParams as LinearLayout.LayoutParams
                params.width = 0
                params.height = LinearLayout.LayoutParams.MATCH_PARENT
                params.weight = 1f
                if (index == 0 && pair.size > 1) params.marginEnd = resources.getDimensionPixelSize(R.dimen.tile_spacing)
                row.addView(view)
            }
            content.addView(row, ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
        }
    }

    private fun tileView(tile: DeckTile, layout: Int, parent: ViewGroup): View {
        val view = layoutInflater.inflate(layout, parent, false)
        val scene = tile.key.startsWith("scene:")
        val audio = tile.key.startsWith("input:")
        view.setBackgroundResource(TileLook.background(tile.tone))
        val current = scene && tile.tone == TileTone.ACTIVE
        val color = getColor(TileLook.accent(tile))
        view.findViewById<ImageView>(R.id.tile_icon).apply {
            setImageResource(if (current) R.drawable.ic_check else TileLook.icon(tile.icon))
            imageTintList = ColorStateList.valueOf(color)
            visibility = if (scene && !current) View.GONE else View.VISIBLE
        }
        view.findViewById<TextView>(R.id.tile_title).text = tile.title
        view.findViewById<TextView>(R.id.tile_status)?.apply {
            text = if (tile.busy) getString(R.string.tile_busy) else tile.status
            setTextColor(color)
            // Rows only spell out what the color alone would not say.
            val needed = layout == R.layout.item_tile_big || audio || tile.busy
            visibility = if (needed) View.VISIBLE else View.GONE
        }
        view.alpha = if (tile.enabled) 1f else DISABLED_ALPHA
        view.isEnabled = tile.enabled
        view.contentDescription = "${tile.title}, ${tile.status}"
        view.setOnClickListener { onTileTapped(tile.key) }
        return view
    }

    private fun closeButton(enabled: Boolean): View {
        val view = layoutInflater.inflate(R.layout.item_close_obs, content, false) as TextView
        view.setText(if (enabled) R.string.obs_close else R.string.obs_close_blocked)
        view.isEnabled = enabled
        // Blocked means unavailable, so it is gray until it can really close something.
        if (!enabled) {
            view.setTextColor(getColor(R.color.off))
            view.setBackgroundResource(R.drawable.bg_row)
        }
        view.setOnClickListener { onTileTapped(DeckTiles.KEY_CLOSE_OBS) }
        return view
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

    override fun send(command: DeckCommand, body: String?) {
        // Closing answers with the app's outcome, not with the deck state.
        val closing = command.key == DeckTiles.KEY_CLOSE_OBS
        obs.command(command.key, command.path, body, parsesState = !closing)
    }

    companion object {
        private const val KEY_LAUNCH = "launch"
        private const val DISABLED_ALPHA = 0.55f
    }
}
