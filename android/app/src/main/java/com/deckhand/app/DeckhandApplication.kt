package com.deckhand.app

import android.app.Application
import com.deckhand.app.core.MonitorCodec
import com.deckhand.app.core.MonitorState
import com.deckhand.app.core.ObsCodec
import com.deckhand.app.core.ObsDeck
import com.deckhand.app.core.SessionStore
import com.deckhand.app.platform.DeckhandController
import com.deckhand.app.platform.KeystoreTokenCipher
import com.deckhand.app.platform.LiveFeature
import com.deckhand.app.platform.SharedPreferencesStore
import com.deckhand.app.platform.SocketTlsTransport

class DeckhandApplication : Application() {
    lateinit var controller: DeckhandController
        private set

    lateinit var obs: LiveFeature<ObsDeck>
        private set

    lateinit var monitor: LiveFeature<MonitorState>
        private set

    override fun onCreate() {
        super.onCreate()
        val sessionStore = SessionStore(
            storage = SharedPreferencesStore(this),
            tokenCipher = KeystoreTokenCipher(),
        )
        controller = DeckhandController(
            sessionStore,
            transport = SocketTlsTransport(),
            pollTransport = SocketTlsTransport(keepAlive = true),
        )
        obs = LiveFeature(controller, "/api/obs", { deck -> if (deck?.studio == null) 3000L else 1000L }, ObsCodec::parse)
        monitor = LiveFeature(controller, "/api/monitor", { 2000L }, MonitorCodec::parse)
    }
}
