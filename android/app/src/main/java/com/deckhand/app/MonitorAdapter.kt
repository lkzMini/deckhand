package com.deckhand.app

import android.content.Context
import android.content.res.ColorStateList
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.BaseAdapter
import android.widget.ProgressBar
import android.widget.TextView
import com.deckhand.app.core.AlertLevel
import com.deckhand.app.core.MonitorCard

class MonitorAdapter(private val context: Context) : BaseAdapter() {
    private val inflater = LayoutInflater.from(context)
    private var cards: List<MonitorCard> = emptyList()
    private var stale = false

    fun submit(newCards: List<MonitorCard>, isStale: Boolean) {
        if (newCards == cards && isStale == stale) return
        cards = newCards
        stale = isStale
        notifyDataSetChanged()
    }

    override fun getCount(): Int = cards.size

    override fun getItem(position: Int): MonitorCard = cards[position]

    override fun getItemId(position: Int): Long = position.toLong()

    override fun areAllItemsEnabled(): Boolean = false

    override fun isEnabled(position: Int): Boolean = cards[position].opensDetails

    override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
        val view = convertView ?: inflater.inflate(R.layout.item_metric, parent, false)
        val holder = (view.tag as? ViewHolder) ?: ViewHolder(view).also { view.tag = it }
        val card = cards[position]
        view.setBackgroundResource(
            when (card.level) {
                AlertLevel.NORMAL -> R.drawable.bg_tile_normal
                AlertLevel.WARNING -> R.drawable.bg_tile_warning
                AlertLevel.CRITICAL -> R.drawable.bg_card_critical
            },
        )
        view.alpha = if (stale) STALE_ALPHA else 1f
        holder.title.text = card.title
        holder.value.text = card.value
        holder.detail.text = card.detail
        holder.bar.visibility = if (card.percent == null) View.INVISIBLE else View.VISIBLE
        holder.bar.progress = card.percent ?: 0
        holder.bar.progressTintList = ColorStateList.valueOf(
            context.getColor(if (card.level == AlertLevel.NORMAL) R.color.off else R.color.warning),
        )
        return view
    }

    private inner class ViewHolder(view: View) {
        val title: TextView = view.findViewById(R.id.metric_title)
        val value: TextView = view.findViewById(R.id.metric_value)
        val detail: TextView = view.findViewById(R.id.metric_detail)
        val bar: ProgressBar = view.findViewById(R.id.metric_bar)
    }

    companion object {
        private const val STALE_ALPHA = 0.55f
    }
}
