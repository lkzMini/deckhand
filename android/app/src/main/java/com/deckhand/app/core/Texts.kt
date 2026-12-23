package com.deckhand.app.core

import java.util.Locale
import java.util.Properties

/**
 * Texts for the Android-free logic, from UTF-8 properties files on the class path. A file named
 * `strings_<language>.properties` overrides the English texts it contains.
 */
object Texts {
    private val values: Properties by lazy {
        val properties = Properties()
        for (name in listOf("strings.properties", "strings_${Locale.getDefault().language}.properties")) {
            Texts::class.java.getResourceAsStream("/com/deckhand/app/$name")?.reader(Charsets.UTF_8)?.use {
                properties.load(it)
            }
        }
        properties
    }

    fun get(key: String, vararg arguments: Any?): String {
        val text = values.getProperty(key) ?: key
        return if (arguments.isEmpty()) text else String.format(Locale.ROOT, text, *arguments)
    }
}
