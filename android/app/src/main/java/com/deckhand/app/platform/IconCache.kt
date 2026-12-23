package com.deckhand.app.platform

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.LruCache
import com.deckhand.app.core.ApiCodec
import com.deckhand.app.core.AppItem
import java.io.File
import java.io.IOException

/**
 * App icons by id and version, kept in memory and in the cache folder, so that each one is downloaded
 * once. A changed icon has a new version and is fetched again. Main thread only.
 */
class IconCache(private val controller: DeckhandController, private val directory: File) {
    private val memory = LruCache<String, Bitmap>(ENTRIES)
    private val requested = HashSet<String>()

    /** The icon if it is at hand; otherwise null, and [onLoaded] runs once it arrives. */
    fun get(app: AppItem, onLoaded: () -> Unit): Bitmap? {
        val version = app.iconVersion ?: return null
        val key = "${app.id}-$version".filter { it.isLetterOrDigit() || it == '-' }
        memory.get(key)?.let { return it }
        val file = File(directory, "$key.png")
        if (file.isFile) {
            BitmapFactory.decodeFile(file.path)?.let {
                memory.put(key, it)
                return it
            }
        }
        if (requested.add(key)) {
            controller.fetchImage("/api/apps/${ApiCodec.pathSegment(app.id)}/icon") { bytes ->
                val bitmap = bytes?.let { BitmapFactory.decodeByteArray(it, 0, it.size) }
                if (bitmap == null) {
                    // Tried again the next time the list is drawn.
                    requested.remove(key)
                    return@fetchImage
                }
                memory.put(key, bitmap)
                save(file, bytes)
                onLoaded()
            }
        }
        return null
    }

    private fun save(file: File, bytes: ByteArray) {
        try {
            directory.mkdirs()
            file.writeBytes(bytes)
        } catch (_: IOException) {
            // Only a cache.
        }
    }

    companion object {
        private const val ENTRIES = 64
    }
}
