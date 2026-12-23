package com.deckhand.app.platform

import com.deckhand.app.core.Texts
import android.os.Handler
import android.os.Looper
import com.deckhand.app.core.ActionGate
import com.deckhand.app.core.ApiCodec
import com.deckhand.app.core.ApiFailure
import com.deckhand.app.core.ApiResult
import com.deckhand.app.core.AppAction
import com.deckhand.app.core.AppActionPolicy
import com.deckhand.app.core.AppItem
import com.deckhand.app.core.AppListLogic
import com.deckhand.app.core.DeckhandTransport
import com.deckhand.app.core.ErrorContext
import com.deckhand.app.core.ErrorMapper
import com.deckhand.app.core.NetworkFailureKind
import com.deckhand.app.core.ObserveResult
import com.deckhand.app.core.PairOutcome
import com.deckhand.app.core.PairingCoordinator
import com.deckhand.app.core.PairingState
import com.deckhand.app.core.ServerAddress
import com.deckhand.app.core.SessionStore
import com.deckhand.app.core.StoredSession
import com.deckhand.app.core.TransportRequest
import com.deckhand.app.core.TransportResult
import java.util.concurrent.CopyOnWriteArraySet
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors

interface ControllerListener {
    fun onPairingChanged() {}
    fun onMainChanged() {}
}

enum class AppListLoadState {
    NOT_LOADED,
    LOADING,
    LOADED,
    FAILED,
}

data class MainSnapshot(
    val session: StoredSession?,
    val apps: List<AppItem>,
    val loadState: AppListLoadState,
    val busyAppIds: Set<String>,
    val statusMessage: String?,
    val statusIsError: Boolean,
)

data class PairingSnapshot(
    val state: PairingState,
    val error: String?,
)

/** Each lane has its own thread and connection, so a slow command does not hold up live state. */
enum class RequestLane(val threadName: String) {
    ACTION("deckhand-io"),
    POLL("deckhand-poll"),
}

/**
 * Application-scoped controller. It survives Activity recreation, keeps pairing and app actions
 * single-flight, and posts every state change back to the main thread. It never polls by itself;
 * [LiveFeature] does so while its screen is visible.
 */
class DeckhandController(
    private val sessionStore: SessionStore,
    private val transport: DeckhandTransport,
    private val pollTransport: DeckhandTransport,
) {
    private val mainHandler = Handler(Looper.getMainLooper())
    private val executor = createExecutor(RequestLane.ACTION)
    private val pollExecutor = createExecutor(RequestLane.POLL)
    private val sessionListeners = ArrayList<() -> Unit>()
    private val listeners = CopyOnWriteArraySet<ControllerListener>()
    private val pairCoordinator = PairingCoordinator(sessionStore)
    private val actionGate = ActionGate()

    private var session: StoredSession? = sessionStore.load()
    private var pairingError: String? = null
    private var pairingOperationId = 0L
    private var sessionEpoch = 0L
    private var loadOperationId = 0L

    private var apps: List<AppItem> = emptyList()
    private var loadState: AppListLoadState = AppListLoadState.NOT_LOADED
    private var statusMessage: String? = null
    private var statusIsError = false

    fun addListener(listener: ControllerListener) {
        listeners.add(listener)
    }

    fun removeListener(listener: ControllerListener) {
        listeners.remove(listener)
    }

    fun currentSession(): StoredSession? = session

    /** For application-scoped observers; they are never removed. */
    fun onSessionChanged(listener: () -> Unit) {
        sessionListeners.add(listener)
    }

    /**
     * Sends one authenticated request and reports on the main thread. If the session or address
     * changed meanwhile, the result is replaced with [ApiResult.Stale].
     */
    fun call(
        method: String,
        path: String,
        body: String?,
        lane: RequestLane,
        callback: (ApiResult) -> Unit,
    ) {
        val current = session ?: return callback(ApiResult.Stale)
        val epoch = sessionEpoch
        val onAction = lane == RequestLane.ACTION
        (if (onAction) executor else pollExecutor).execute {
            val request = TransportRequest(method, path, body, current.token)
            val result = executeRequest(
                current.address,
                current.pinFingerprint,
                request,
                if (onAction) transport else pollTransport,
                if (onAction) ACTION_TIMEOUT_MS else TIMEOUT_MS,
            )
            mainHandler.post {
                callback(if (epoch == sessionEpoch) toApiResult(result, current.address) else ApiResult.Stale)
            }
        }
    }

    /** The PNG of an app's icon, or null when the PC has none or cannot be reached. */
    fun fetchImage(path: String, callback: (ByteArray?) -> Unit) {
        val current = session ?: return callback(null)
        val epoch = sessionEpoch
        executor.execute {
            val request = TransportRequest("GET", path, null, current.token)
            val result = executeRequest(current.address, current.pinFingerprint, request, timeoutMs = TIMEOUT_MS)
            val image = (result as? TransportResult.HttpResponse)?.takeIf { it.statusCode == 200 }?.image
            mainHandler.post { callback(if (epoch == sessionEpoch) image else null) }
        }
    }

    /** Called when no screen shows live state, so no idle connection is left open. */
    fun releasePollConnection() {
        pollExecutor.execute { pollTransport.disconnect() }
    }

    private fun toApiResult(result: TransportResult, address: ServerAddress): ApiResult = when (result) {
        is TransportResult.Failure -> ApiResult.Failure(
            ApiFailure(
                ErrorMapper.networkMessage(result.kind, address),
                stopsPolling = result.kind == NetworkFailureKind.PIN_MISMATCH,
            ),
        )
        is TransportResult.HttpResponse -> if (result.statusCode == 200) {
            ApiResult.Success(result.body)
        } else {
            ApiResult.Failure(
                ApiFailure(
                    ErrorMapper.httpMessage(
                        result.statusCode,
                        result.body,
                        ErrorContext.ACTION,
                        result.retryAfterHeaderSeconds,
                    ),
                    stopsPolling = result.statusCode == 401 || result.statusCode == 404,
                ),
            )
        }
    }

    fun mainSnapshot(): MainSnapshot = MainSnapshot(
        session = session,
        apps = apps,
        loadState = loadState,
        busyAppIds = actionGate.busyIds(),
        statusMessage = statusMessage,
        statusIsError = statusIsError,
    )

    fun pairingSnapshot(): PairingSnapshot = PairingSnapshot(pairCoordinator.state, pairingError)

    fun prepareFreshPairing() {
        if (pairCoordinator.state is PairingState.Paired) {
            pairCoordinator.resetPairedState()
        }
        pairingError = null
        notifyPairing()
    }

    // ---- Pairing ----

    fun startPairingObservation(
        address: ServerAddress,
        rawCode: String,
        rawDeviceName: String,
    ): String? {
        if (pairCoordinator.state is PairingState.Paired) {
            pairCoordinator.resetPairedState()
        }
        pairingError = null
        val validationError = pairCoordinator.beginObservation(address, rawCode, rawDeviceName)
        if (validationError != null) {
            pairingError = validationError
            notifyPairing()
            return validationError
        }

        val operationId = ++pairingOperationId
        notifyPairing()
        executor.execute {
            val result = try {
                transport.observeCertificate(address, TIMEOUT_MS)
            } catch (_: Exception) {
                ObserveResult.Failure(NetworkFailureKind.NETWORK_ERROR)
            }
            mainHandler.post {
                if (operationId != pairingOperationId) return@post
                if (pairCoordinator.state !is PairingState.Observing) return@post
                when (result) {
                    is ObserveResult.Certificate -> {
                        if (!pairCoordinator.observationSucceeded(result.fingerprint)) {
                            pairCoordinator.observationFailed()
                            pairingError = ErrorMapper.invalidResponseMessage()
                        }
                    }
                    is ObserveResult.Failure -> {
                        pairCoordinator.observationFailed()
                        pairingError = ErrorMapper.networkMessage(result.kind, address)
                    }
                }
                notifyPairing()
            }
        }
        return null
    }

    fun confirmPairing() {
        val pending = pairCoordinator.beginPairing() ?: return
        pairingError = null
        val operationId = ++pairingOperationId
        notifyPairing()
        executor.execute {
            val request = TransportRequest(
                method = "POST",
                path = "/api/pair",
                body = ApiCodec.encodePairRequest(pending.code, pending.deviceName),
                bearerToken = null,
            )
            val result = executeRequest(pending.address, pending.fingerprint, request)
            mainHandler.post {
                if (operationId != pairingOperationId) return@post
                if (pairCoordinator.state !is PairingState.Pairing) return@post
                when (val outcome = pairCoordinator.completePairing(result)) {
                    is PairOutcome.Success -> {
                        session = outcome.session
                        changeSession()
                        pairingError = null
                    }
                    is PairOutcome.Failure -> {
                        pairingError = outcome.message
                    }
                    PairOutcome.Ignored -> Unit
                }
                notifyPairing()
                notifyMain()
            }
        }
    }

    fun cancelPairing() {
        when (pairCoordinator.state) {
            is PairingState.Observing, is PairingState.AwaitingConfirmation -> {
                pairingOperationId++
                pairCoordinator.cancel()
                pairingError = null
                notifyPairing()
            }
            else -> Unit
        }
    }

    // ---- Main screen ----

    /** Fetches the list once when the main screen becomes visible for a new session/address. */
    fun ensureAppsLoaded() {
        if (session == null) return
        if (loadState == AppListLoadState.NOT_LOADED) {
            startLoad()
        }
    }

    /** Explicit user refresh; also usable to retry after an error. */
    fun refreshApps() {
        if (session == null) return
        if (loadState == AppListLoadState.LOADING) return
        statusMessage = null
        statusIsError = false
        startLoad()
    }

    private fun startLoad(keepMessage: Boolean = false) {
        val current = session ?: return
        loadState = AppListLoadState.LOADING
        val operationId = ++loadOperationId
        val epoch = sessionEpoch
        notifyMain()
        executor.execute {
            val request = TransportRequest("GET", "/api/apps", null, current.token)
            val result = executeRequest(current.address, current.pinFingerprint, request)
            mainHandler.post {
                if (epoch != sessionEpoch || operationId != loadOperationId) return@post
                when (result) {
                    is TransportResult.Failure -> {
                        loadState = AppListLoadState.FAILED
                        statusMessage = ErrorMapper.networkMessage(result.kind, current.address)
                        statusIsError = true
                    }
                    is TransportResult.HttpResponse -> {
                        if (result.statusCode == 200) {
                            val parsed = ApiCodec.parseApps(result.body)
                            if (parsed == null) {
                                loadState = AppListLoadState.FAILED
                                statusMessage = ErrorMapper.invalidResponseMessage()
                                statusIsError = true
                            } else {
                                apps = parsed
                                loadState = AppListLoadState.LOADED
                                if (!keepMessage) {
                                    statusMessage = null
                                    statusIsError = false
                                }
                            }
                        } else {
                            loadState = AppListLoadState.FAILED
                            statusMessage = ErrorMapper.httpMessage(
                                result.statusCode,
                                result.body,
                                ErrorContext.LIST,
                                result.retryAfterHeaderSeconds,
                            )
                            statusIsError = true
                        }
                    }
                }
                notifyMain()
            }
        }
    }

    fun updateAddress(address: ServerAddress): String? {
        val current = session ?: return Texts.get("deckhand_controller.pair_the_phone_with_the_pc")
        if (actionGate.busyIds().isNotEmpty() || loadState == AppListLoadState.LOADING) {
            return Texts.get("deckhand_controller.wait_for_the_current_request_to")
        }
        if (!sessionStore.updateAddress(address)) {
            return Texts.get("deckhand_controller.could_not_save_the_new_address")
        }
        session = current.copy(address = address)
        changeSession()
        notifyMain()
        return null
    }

    fun performAction(appId: String, action: AppAction) {
        val current = session ?: return
        val app = apps.firstOrNull { it.id == appId } ?: return
        if (!AppActionPolicy.canInvoke(app, action)) return
        if (action == AppAction.FORCE_CLOSE && !AppActionPolicy.canOfferForceClose(app)) return
        if (!actionGate.tryStart(appId)) return

        statusMessage = null
        statusIsError = false
        val epoch = sessionEpoch
        notifyMain()
        executor.execute {
            val request = TransportRequest(
                method = "POST",
                path = ApiCodec.actionPath(appId, action),
                body = null,
                bearerToken = current.token,
            )
            val result = executeRequest(current.address, current.pinFingerprint, request)
            mainHandler.post {
                if (epoch != sessionEpoch) {
                    actionGate.finish(appId)
                    return@post
                }
                actionGate.finish(appId)
                val appName = apps.firstOrNull { it.id == appId }?.name ?: appId
                when (result) {
                    is TransportResult.Failure -> {
                        statusMessage = ErrorMapper.networkMessage(result.kind, current.address)
                        statusIsError = true
                    }
                    is TransportResult.HttpResponse -> {
                        if (result.statusCode == 200) {
                            val parsed = ApiCodec.parseActionResult(result.body, appId, action, app.launchOnly)
                            if (parsed == null) {
                                statusMessage = ErrorMapper.invalidResponseMessage()
                                statusIsError = true
                            } else {
                                apps = AppListLogic.applyActionResult(apps, parsed)
                                statusMessage = AppListLogic.successMessage(appName, action, parsed.outcome)
                                statusIsError = false
                            }
                        } else {
                            statusMessage = ErrorMapper.httpMessage(
                                result.statusCode,
                                result.body,
                                ErrorContext.ACTION,
                                result.retryAfterHeaderSeconds,
                            )
                            statusIsError = true
                            // The list here is out of date: read it again and keep the explanation.
                            if (result.statusCode == 404) startLoad(keepMessage = true)
                        }
                    }
                }
                notifyMain()
            }
        }
    }

    private fun changeSession() {
        sessionEpoch++
        resetMainState()
        for (listener in sessionListeners) listener()
    }

    private fun resetMainState() {
        loadOperationId++
        apps = emptyList()
        loadState = AppListLoadState.NOT_LOADED
        statusMessage = null
        statusIsError = false
        actionGate.clear()
    }

    private fun executeRequest(
        address: ServerAddress,
        pinnedFingerprint: String,
        request: TransportRequest,
        via: DeckhandTransport = transport,
        timeoutMs: Int = ACTION_TIMEOUT_MS,
    ): TransportResult {
        return try {
            via.request(address, pinnedFingerprint, request, timeoutMs)
        } catch (_: Exception) {
            TransportResult.Failure(NetworkFailureKind.NETWORK_ERROR)
        }
    }

    private fun notifyPairing() {
        for (listener in listeners) {
            listener.onPairingChanged()
        }
    }

    private fun notifyMain() {
        for (listener in listeners) {
            listener.onMainChanged()
        }
    }

    companion object {
        private const val TIMEOUT_MS = 6000

        /** Closing an app takes the PC up to four seconds plus the OBS check before it. */
        private const val ACTION_TIMEOUT_MS = 12_000

        private fun createExecutor(lane: RequestLane): ExecutorService =
            Executors.newSingleThreadExecutor { runnable ->
                Thread(runnable, lane.threadName).apply { isDaemon = true }
            }
    }
}
