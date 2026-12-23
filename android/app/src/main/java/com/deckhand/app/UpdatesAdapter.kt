package com.deckhand.app

import android.content.Context
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.BaseAdapter
import android.widget.CheckBox
import android.widget.TextView
import com.deckhand.app.core.UpdateItem
import com.deckhand.app.core.UpdateLogic
import com.deckhand.app.core.UpdateStatus

class UpdatesAdapter(private val context: Context) : BaseAdapter() {
    private val inflater = LayoutInflater.from(context)
    private var items: List<UpdateItem> = emptyList()
    private var selected: Set<String> = emptySet()
    private var selectable: Set<String> = emptySet()

    fun submit(newItems: List<UpdateItem>, newSelected: Set<String>, newSelectable: Set<String>) {
        if (newItems == items && newSelected == selected && newSelectable == selectable) return
        items = newItems
        selected = newSelected
        selectable = newSelectable
        notifyDataSetChanged()
    }

    override fun getCount(): Int = items.size

    override fun getItem(position: Int): UpdateItem = items[position]

    override fun getItemId(position: Int): Long = position.toLong()

    override fun areAllItemsEnabled(): Boolean = false

    override fun isEnabled(position: Int): Boolean = items[position].id in selectable

    override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
        val view = convertView ?: inflater.inflate(R.layout.item_update, parent, false)
        val holder = (view.tag as? ViewHolder) ?: ViewHolder(view).also { view.tag = it }
        val item = items[position]
        holder.check.isChecked = item.id in selected
        holder.check.isEnabled = item.id in selectable
        holder.name.text = item.name
        holder.versions.text = UpdateLogic.versions(item)
        val status = UpdateLogic.statusText(item)
        holder.status.visibility = if (status == null) View.GONE else View.VISIBLE
        holder.status.text = status
        holder.status.setTextColor(
            context.getColor(
                when (item.status) {
                    UpdateStatus.DONE -> R.color.ok
                    UpdateStatus.FAILED, UpdateStatus.RESTART_REQUIRED -> R.color.warning
                    UpdateStatus.CANCELLED -> R.color.off
                    else -> R.color.text_primary
                },
            ),
        )
        return view
    }

    private class ViewHolder(view: View) {
        val check: CheckBox = view.findViewById(R.id.update_check)
        val name: TextView = view.findViewById(R.id.update_name)
        val versions: TextView = view.findViewById(R.id.update_versions)
        val status: TextView = view.findViewById(R.id.update_status)
    }
}
