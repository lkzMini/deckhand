package com.deckhand.app

import android.app.Application
import com.deckhand.app.core.SessionStore
import com.deckhand.app.platform.DeckhandController
import com.deckhand.app.platform.KeystoreTokenCipher
import com.deckhand.app.platform.SharedPreferencesStore
import com.deckhand.app.platform.SocketTlsTransport

class DeckhandApplication : Application() {
    lateinit var controller: DeckhandController
        private set

    override fun onCreate() {
        super.onCreate()
        val sessionStore = SessionStore(
            storage = SharedPreferencesStore(this),
            tokenCipher = KeystoreTokenCipher(),
        )
        controller = DeckhandController(sessionStore, SocketTlsTransport())
    }
}
