package com.deckhand.app

import android.content.Context
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.BaseAdapter
import android.widget.Button
import android.widget.TextView
import com.deckhand.app.core.AppAction
import com.deckhand.app.core.AppActionPolicy
import com.deckhand.app.core.AppItem

class AppsAdapter(
    context: Context,
    private val listener: Listener,
) : BaseAdapter() {
    interface Listener {
        fun onActionRequested(app: AppItem, action: AppAction)
    }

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

    override fun hasStableIds(): Boolean = false

    override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
        val view = convertView ?: inflater.inflate(R.layout.item_app, parent, false)
        val holder = (view.tag as? ViewHolder) ?: ViewHolder(view).also { view.tag = it }
        val app = items[position]
        val busy = app.id in busyIds

        holder.name.text = app.name
        val statusResource = when {
            busy && app.running -> R.string.app_status_running_busy
            busy -> R.string.app_status_stopped_busy
            app.running -> R.string.app_status_running
            else -> R.string.app_status_stopped
        }
        holder.status.setText(statusResource)

        holder.launch.isEnabled = !busy
        holder.close.isEnabled = !busy && AppActionPolicy.canInvoke(app, AppAction.CLOSE)

        val offerForceClose = AppActionPolicy.canOfferForceClose(app)
        holder.forceClose.visibility = if (offerForceClose) View.VISIBLE else View.GONE
        holder.forceClose.isEnabled = !busy && AppActionPolicy.canInvoke(app, AppAction.FORCE_CLOSE)

        holder.launch.setOnClickListener { listener.onActionRequested(app, AppAction.LAUNCH) }
        holder.close.setOnClickListener { listener.onActionRequested(app, AppAction.CLOSE) }
        holder.forceClose.setOnClickListener { listener.onActionRequested(app, AppAction.FORCE_CLOSE) }
        return view
    }

    private class ViewHolder(view: View) {
        val name: TextView = view.findViewById(R.id.app_name)
        val status: TextView = view.findViewById(R.id.app_status)
        val launch: Button = view.findViewById(R.id.launch_button)
        val close: Button = view.findViewById(R.id.close_button)
        val forceClose: Button = view.findViewById(R.id.force_close_button)
    }
}
