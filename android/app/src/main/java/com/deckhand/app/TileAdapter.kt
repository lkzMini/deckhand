package com.deckhand.app

import android.content.Context
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.BaseAdapter
import android.widget.ImageView
import android.widget.TextView
import com.deckhand.app.core.DeckTile
import com.deckhand.app.core.TileIcon
import com.deckhand.app.core.TileTone

class TileAdapter(private val context: Context) : BaseAdapter() {
    private val inflater = LayoutInflater.from(context)
    private var tiles: List<DeckTile> = emptyList()

    fun submit(newTiles: List<DeckTile>) {
        // Polling mostly returns the same state; skip the relayout then.
        if (newTiles == tiles) return
        tiles = newTiles
        notifyDataSetChanged()
    }

    override fun getCount(): Int = tiles.size

    override fun getItem(position: Int): DeckTile = tiles[position]

    override fun getItemId(position: Int): Long = position.toLong()

    override fun areAllItemsEnabled(): Boolean = false

    override fun isEnabled(position: Int): Boolean = tiles[position].enabled

    override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
        val view = convertView ?: inflater.inflate(R.layout.item_tile, parent, false)
        val holder = (view.tag as? ViewHolder) ?: ViewHolder(view).also { view.tag = it }
        val tile = tiles[position]
        val background = when (tile.tone) {
            TileTone.NORMAL -> R.drawable.bg_tile_normal
            TileTone.ACTIVE -> R.drawable.bg_tile_active
            TileTone.LIVE -> R.drawable.bg_tile_live
            TileTone.WARNING -> R.drawable.bg_tile_warning
        }
        val icon = when (tile.icon) {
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
        view.setBackgroundResource(background)
        view.alpha = if (tile.enabled) 1f else DISABLED_ALPHA
        holder.icon.setImageResource(icon)
        holder.title.text = tile.title
        holder.status.text = if (tile.busy) context.getString(R.string.tile_busy) else tile.status
        return view
    }

    private class ViewHolder(view: View) {
        val icon: ImageView = view.findViewById(R.id.tile_icon)
        val title: TextView = view.findViewById(R.id.tile_title)
        val status: TextView = view.findViewById(R.id.tile_status)
    }

    companion object {
        private const val DISABLED_ALPHA = 0.55f
    }
}
