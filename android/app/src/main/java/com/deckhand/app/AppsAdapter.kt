package com.deckhand.app

import android.content.Context
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.BaseAdapter
import android.widget.ImageView
import android.widget.TextView
import com.deckhand.app.core.AppItem
import com.deckhand.app.platform.IconCache

/** The icon grid. An app without an icon shows its first letter. */
class AppsAdapter(
    private val context: Context,
    private val icons: IconCache,
) : BaseAdapter() {
    private val inflater = LayoutInflater.from(context)
    private var items: List<AppItem> = emptyList()
    private var busyIds: Set<String> = emptySet()

    fun submit(apps: List<AppItem>, busy: Set<String>) {
        items = apps
        busyIds = busy
        notifyDataSetChanged()
    }

    override fun getCount(): Int = items.size

    override fun getItem(position: Int): AppItem = items[position]

    override fun getItemId(position: Int): Long = position.toLong()

    override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
        val view = convertView ?: inflater.inflate(R.layout.item_app, parent, false)
        val holder = (view.tag as? ViewHolder) ?: ViewHolder(view).also { view.tag = it }
        val app = items[position]
        val icon = icons.get(app) { notifyDataSetChanged() }

        holder.name.text = app.name
        holder.letter.text = if (icon == null) app.name.take(1).uppercase() else null
        holder.icon.setImageBitmap(icon)
        holder.dot.visibility = if (app.running) View.VISIBLE else View.GONE
        view.alpha = if (app.id in busyIds) BUSY_ALPHA else 1f
        view.contentDescription = when {
            app.id in busyIds -> context.getString(R.string.app_working, app.name)
            app.running -> context.getString(R.string.app_running_description, app.name)
            else -> app.name
        }
        return view
    }

    private class ViewHolder(view: View) {
        val name: TextView = view.findViewById(R.id.app_name)
        val letter: TextView = view.findViewById(R.id.app_letter)
        val icon: ImageView = view.findViewById(R.id.app_icon)
        val dot: View = view.findViewById(R.id.app_dot)
    }

    companion object {
        private const val BUSY_ALPHA = 0.5f
    }
}
