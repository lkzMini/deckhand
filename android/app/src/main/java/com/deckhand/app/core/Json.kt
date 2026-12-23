package com.deckhand.app.core

import org.json.JSONArray
import org.json.JSONObject

/** Strict readers: a missing or mistyped field is null, never coerced. */
internal object Json {
    fun parseObjectOrNull(body: String): JSONObject? {
        if (body.isBlank()) return null
        return try {
            JSONObject(body)
        } catch (_: Exception) {
            null
        }
    }
}

internal fun JSONObject.optionalString(name: String): String? = opt(name) as? String

internal fun JSONObject.requiredNonBlankString(name: String): String? =
    optionalString(name)?.takeIf { it.isNotBlank() }

internal fun JSONObject.requiredBoolean(name: String): Boolean? = opt(name) as? Boolean

internal fun JSONObject.requiredLong(name: String): Long? = (opt(name) as? Number)?.toLong()

internal fun JSONObject.requiredDouble(name: String): Double? = (opt(name) as? Number)?.toDouble()

/** Maps every element, or returns null when the array is missing or any element is invalid. */
internal fun <T : Any> JSONObject.requiredList(name: String, parse: (JSONObject) -> T?): List<T>? {
    val array: JSONArray = optJSONArray(name) ?: return null
    val result = ArrayList<T>(array.length())
    for (i in 0 until array.length()) {
        val item = array.optJSONObject(i) ?: return null
        result.add(parse(item) ?: return null)
    }
    return result
}
