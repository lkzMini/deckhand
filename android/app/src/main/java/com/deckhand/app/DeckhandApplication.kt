package com.deckhand.app

import android.app.Application
import com.deckhand.app.core.MonitorCodec
import com.deckhand.app.core.MonitorState
import com.deckhand.app.core.ObsCodec
import com.deckhand.app.core.ObsDeck
import com.deckhand.app.core.PcCodec
import com.deckhand.app.core.PcState
import com.deckhand.app.core.SessionStore
import com.deckhand.app.core.WingetCodec
import com.deckhand.app.core.WingetPhase
import com.deckhand.app.core.WingetState
import com.deckhand.app.platform.DeckhandController
import com.deckhand.app.platform.IconCache
import com.deckhand.app.platform.KeepScreenOn
import com.deckhand.app.platform.KeystoreTokenCipher
import com.deckhand.app.platform.LiveFeature
import com.deckhand.app.platform.SharedPreferencesStore
import com.deckhand.app.platform.SocketTlsTransport
import java.io.File

class DeckhandApplication : Application() {
    lateinit var controller: DeckhandController
        private set

    lateinit var icons: IconCache
        private set

    lateinit var keepScreenOn: KeepScreenOn
        private set

    lateinit var obs: LiveFeature<ObsDeck>
        private set

    lateinit var monitor: LiveFeature<MonitorState>
        private set

    lateinit var pc: LiveFeature<PcState>
        private set

    lateinit var winget: LiveFeature<WingetState>
        private set

    override fun onCreate() {
        super.onCreate()
        keepScreenOn = KeepScreenOn(this)
        val sessionStore = SessionStore(
            storage = SharedPreferencesStore(this),
            tokenCipher = KeystoreTokenCipher(),
        )
        controller = DeckhandController(
            sessionStore,
            transport = SocketTlsTransport(),
            pollTransport = SocketTlsTransport(keepAlive = true),
        )
        icons = IconCache(controller, File(cacheDir, "icons"))
        obs = LiveFeature(controller, "/api/obs", { deck -> if (deck?.studio == null && deck?.streamMode?.running != true) 3000L else 1000L }, ObsCodec::parse)
        pc = LiveFeature(
            controller,
            "/api/pc",
            { state -> if (state?.pendingPower == null) 3000L else 1000L },
            PcCodec::parse,
        )
        winget = LiveFeature(
            controller,
            "/api/winget",
            { state -> if (state?.phase == WingetPhase.IDLE) 5000L else 1500L },
            WingetCodec::parse,
        )
        monitor = LiveFeature(controller, "/api/monitor", { 2000L }, MonitorCodec::parse)
    }
}
