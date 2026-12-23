package com.deckhand.app

import com.deckhand.app.core.TileIcon
import com.deckhand.app.core.TileTone

/** How a tile's icon and tone look. */
object TileLook {
    fun background(tone: TileTone): Int = when (tone) {
        TileTone.NORMAL -> R.drawable.bg_tile_normal
        TileTone.ACTIVE -> R.drawable.bg_tile_active
        TileTone.LIVE -> R.drawable.bg_tile_live
        TileTone.WARNING -> R.drawable.bg_tile_warning
    }

    fun icon(icon: TileIcon): Int = when (icon) {
        TileIcon.STREAM -> R.drawable.ic_stream
        TileIcon.RECORD -> R.drawable.ic_record
        TileIcon.PAUSE -> R.drawable.ic_pause
        TileIcon.RESUME -> R.drawable.ic_play
        TileIcon.MICROPHONE -> R.drawable.ic_mic
        TileIcon.MICROPHONE_OFF -> R.drawable.ic_mic_off
        TileIcon.SCENE -> R.drawable.ic_scene
        TileIcon.STREAM_MODE -> R.drawable.ic_stream_mode
        TileIcon.VOLUME -> R.drawable.ic_volume
        TileIcon.VOLUME_OFF -> R.drawable.ic_volume_off
        TileIcon.PLAY_PAUSE -> R.drawable.ic_play_pause
        TileIcon.PREVIOUS -> R.drawable.ic_previous
        TileIcon.NEXT -> R.drawable.ic_next
        TileIcon.STOP -> R.drawable.ic_stop
        TileIcon.SEND -> R.drawable.ic_send
        TileIcon.UPDATES -> R.drawable.ic_updates
        TileIcon.LOCK -> R.drawable.ic_lock
        TileIcon.SLEEP -> R.drawable.ic_sleep
        TileIcon.RESTART -> R.drawable.ic_restart
        TileIcon.POWER -> R.drawable.ic_power
    }
}
