package com.deckhand.app

import android.content.Intent
import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.GridView
import android.widget.SeekBar
import android.widget.TextView
import com.deckhand.app.core.DeckCommand
import com.deckhand.app.core.PcCodec
import com.deckhand.app.core.PcTiles

/** Sound, media keys, power, and the way to app updates and sharing. */
class PcActivity : TileActivity(R.layout.activity_pc, NavTab.PC) {
    private lateinit var adapter: TileAdapter
    private lateinit var grid: GridView
    private lateinit var emptyPanel: View
    private lateinit var emptyText: TextView
    private lateinit var emptyButton: Button
    private lateinit var volumePanel: View
    private lateinit var volumeText: TextView
    private lateinit var volumeBar: SeekBar
    private lateinit var cancelPowerButton: Button
    private var draggingVolume = false

    private val pc get() = deckhand.pc
    private val onChanged: () -> Unit = { render() }

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        grid = findViewById(R.id.tile_grid)
        emptyPanel = findViewById(R.id.empty_panel)
        emptyText = findViewById(R.id.empty_text)
        emptyButton = findViewById(R.id.empty_button)
        volumePanel = findViewById(R.id.volume_panel)
        volumeText = findViewById(R.id.volume_text)
        volumeBar = findViewById(R.id.volume_bar)
        cancelPowerButton = findViewById(R.id.cancel_power_button)

        emptyButton.setText(R.string.action_retry)
        emptyButton.setOnClickListener { pc.refresh() }
        cancelPowerButton.setOnClickListener { pc.command(PcTiles.KEY_CANCEL_POWER, PcTiles.CANCEL_POWER_PATH) }
        adapter = TileAdapter(this)
        grid.adapter = adapter
        grid.setOnItemClickListener { _, _, position, _ ->
            when (val key = adapter.getItem(position).key) {
                PcTiles.KEY_SEND -> startActivity(Intent(this, ShareActivity::class.java))
                PcTiles.KEY_UPDATES -> startActivity(Intent(this, UpdatesActivity::class.java))
                else -> onTileTapped(key)
            }
        }
        volumeBar.setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
            override fun onProgressChanged(bar: SeekBar, progress: Int, fromUser: Boolean) {
                volumeText.text = getString(R.string.pc_volume, progress)
                // Keyboard and accessibility changes come without a touch gesture.
                if (fromUser && !draggingVolume) sendVolume(progress)
            }

            override fun onStartTrackingTouch(bar: SeekBar) {
                draggingVolume = true
            }

            override fun onStopTrackingTouch(bar: SeekBar) {
                draggingVolume = false
                sendVolume(bar.progress)
            }
        })
    }

    override fun onScreenStarted() = pc.attach(onChanged)

    override fun onScreenStopped() {
        draggingVolume = false
        pc.detach(onChanged)
    }

    override fun currentCommand(key: String): DeckCommand? {
        val state = pc.value ?: return null
        if (pc.stale || key in pc.busyKeys) return null
        return PcTiles.command(state, key)
    }

    override fun send(command: DeckCommand, body: String?) = pc.command(command.key, command.path, body)

    private fun sendVolume(percent: Int) = pc.command(KEY_VOLUME, "/api/audio/volume", PcCodec.volumeBody(percent))

    private fun render() {
        val state = pc.value
        val failure = pc.failure
        val loaded = if (state == null) View.GONE else View.VISIBLE
        grid.visibility = loaded
        emptyPanel.visibility = if (state == null) View.VISIBLE else View.GONE
        volumePanel.visibility = if (state?.output == null) View.GONE else View.VISIBLE
        cancelPowerButton.visibility = if (state?.pendingPower == null) View.GONE else View.VISIBLE
        if (state == null) {
            emptyText.text = failure?.message ?: getString(R.string.pc_loading)
            emptyButton.visibility = if (failure == null) View.GONE else View.VISIBLE
            showBanner(null, isError = false)
            syncConfirmation()
            return
        }

        adapter.submit(PcTiles.build(state, pc.busyKeys, live = !pc.stale))
        cancelPowerButton.isEnabled = PcTiles.KEY_CANCEL_POWER !in pc.busyKeys
        val volumeBusy = KEY_VOLUME in pc.busyKeys
        volumeBar.isEnabled = !pc.stale && !volumeBusy
        if (state.output != null && !draggingVolume && !volumeBusy) {
            volumeBar.progress = state.output.percent
            volumeText.text = getString(R.string.pc_volume, state.output.percent)
        }

        when {
            state.pendingPower != null && failure == null -> showBanner(PcTiles.notice(state), isError = false)
            pc.message != null -> showBanner(pc.message, pc.messageIsError)
            failure != null -> showBanner(failure.message, isError = true)
            else -> showBanner(PcTiles.notice(state), isError = true)
        }
        syncConfirmation()
    }

    companion object {
        private const val KEY_VOLUME = "volume"
    }
}
