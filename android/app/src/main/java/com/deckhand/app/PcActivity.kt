package com.deckhand.app

import android.content.Intent
import android.content.res.ColorStateList
import android.os.Bundle
import android.view.View
import android.widget.SeekBar
import android.widget.TextView
import com.deckhand.app.core.PcCodec
import com.deckhand.app.core.PcState
import com.deckhand.app.core.PcTiles

/** Sound, media keys, lock, and the way to app updates, sharing and power. */
class PcActivity : PcScreen(R.layout.activity_pc) {
    private lateinit var content: View
    private lateinit var volumePanel: View
    private lateinit var volumeText: TextView
    private lateinit var volumeBar: SeekBar
    private var draggingVolume = false

    override fun onScreenCreated(savedInstanceState: Bundle?) {
        super.onScreenCreated(savedInstanceState)
        content = findViewById(R.id.pc_content) ?: findViewById(R.id.pc_columns)
        volumePanel = findViewById(R.id.volume_panel)
        volumeText = findViewById(R.id.volume_text)
        volumeBar = findViewById(R.id.volume_bar)
        for ((id, key) in commands) findViewById<View>(id).setOnClickListener { onTileTapped(key) }
        findViewById<View>(R.id.send).setOnClickListener { startActivity(Intent(this, ShareActivity::class.java)) }
        findViewById<View>(R.id.updates).setOnClickListener { startActivity(Intent(this, UpdatesActivity::class.java)) }
        findViewById<View>(R.id.power).setOnClickListener { startActivity(Intent(this, PowerActivity::class.java)) }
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

    override fun onScreenStopped() {
        draggingVolume = false
        super.onScreenStopped()
    }

    override fun renderState(state: PcState?) {
        content.visibility = if (state == null) View.GONE else View.VISIBLE
        if (state == null) {
            val failure = pc.failure
            showEmpty(
                if (failure == null) R.drawable.ic_pc else R.drawable.ic_warning,
                failure?.let { getString(R.string.offline_title) },
                failure?.message ?: getString(R.string.pc_loading),
                failure?.let { R.string.action_retry to { pc.refresh() } },
                failure?.let { R.string.action_connection_settings to { openConnection() } },
            )
            return
        }
        hideEmpty()

        for ((id, key) in commands) setUsable(findViewById(id), currentCommand(key) != null)
        val muted = state.output?.muted == true
        findViewById<TextView>(R.id.mute_sound).apply {
            setText(if (muted) R.string.pc_unmute_sound else R.string.pc_mute_sound)
            setBackgroundResource(if (muted) R.drawable.bg_tile_warning else R.drawable.bg_row)
            setStartIcon(if (muted) R.drawable.ic_volume_off else R.drawable.ic_volume, muted)
        }
        val micMuted = state.microphoneMuted == true
        findViewById<TextView>(R.id.mute_mic).apply {
            setText(if (micMuted) R.string.pc_unmute_mic else R.string.pc_mute_mic)
            setBackgroundResource(if (micMuted) R.drawable.bg_tile_warning else R.drawable.bg_row)
            setStartIcon(if (micMuted) R.drawable.ic_mic_off else R.drawable.ic_mic, micMuted)
        }

        volumePanel.visibility = if (state.output == null) View.GONE else View.VISIBLE
        val volumeBusy = KEY_VOLUME in pc.busyKeys
        volumeBar.isEnabled = !pc.stale && !volumeBusy
        if (state.output != null && !draggingVolume && !volumeBusy) {
            volumeBar.progress = state.output.percent
            volumeText.text = getString(R.string.pc_volume, state.output.percent)
        }
    }

    private fun TextView.setStartIcon(icon: Int, muted: Boolean) {
        setCompoundDrawablesRelativeWithIntrinsicBounds(icon, 0, 0, 0)
        compoundDrawableTintList =
            ColorStateList.valueOf(getColor(if (muted) R.color.warning else R.color.text_primary))
    }

    private fun sendVolume(percent: Int) = pc.command(KEY_VOLUME, "/api/audio/volume", PcCodec.volumeBody(percent))

    private companion object {
        const val KEY_VOLUME = "volume"
        val commands = listOf(
            R.id.mute_sound to PcTiles.KEY_OUTPUT,
            R.id.mute_mic to PcTiles.KEY_MICROPHONE,
            R.id.media_previous to "media:previous",
            R.id.media_play to "media:play",
            R.id.media_next to "media:next",
            R.id.media_stop to "media:stop",
            R.id.lock to "power:lock",
        )
    }
}
