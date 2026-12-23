package com.deckhand.app.platform

import android.os.Handler
import android.os.Looper
import com.deckhand.app.core.ApiFailure
import com.deckhand.app.core.ApiResult
import com.deckhand.app.core.ErrorMapper
import com.deckhand.app.core.LiveState
import com.deckhand.app.core.PollPolicy

/**
 * Keeps one kind of PC state up to date while a screen shows it. Polling runs only between
 * [attach] and [detach]; commands already sent finish even if the screen goes away.
 */
class LiveFeature<T : Any>(
    private val controller: DeckhandController,
    private val path: String,
    private val intervalMs: (T?) -> Long,
    private val parse: (String) -> T?,
) {
    private val handler = Handler(Looper.getMainLooper())
    private val state = LiveState<T>()
    private val pollRunnable = Runnable { poll() }
    private var listener: (() -> Unit)? = null

    var message: String? = null
        private set
    var messageIsError = false
        private set

    val value: T? get() = state.value
    val failure: ApiFailure? get() = state.failure
    val stale: Boolean get() = state.stale
    val busyKeys: Set<String> get() = state.busyKeys

    init {
        controller.onSessionChanged {
            state.reset()
            clearMessage()
            if (listener != null) pollNow()
        }
    }

    fun attach(onChanged: () -> Unit) {
        listener = onChanged
        onChanged()
        pollNow()
    }

    fun detach(onChanged: () -> Unit) {
        // A recreated screen may already have attached itself.
        if (listener !== onChanged) return
        listener = null
        handler.removeCallbacks(pollRunnable)
        controller.releasePollConnection()
    }

    /** Explicit refresh; also resumes polling after a failure that stopped it. */
    fun refresh() {
        clearMessage()
        pollNow()
    }

    fun clearMessage() {
        message = null
        messageIsError = false
    }

    /**
     * Sends a command. Endpoints that answer with the feature's own state update it directly;
     * others pass [parsesState] = false and the state is read again.
     */
    fun command(
        key: String,
        path: String,
        body: String? = null,
        successMessage: String? = null,
        parsesState: Boolean = true,
        onSuccess: (() -> Unit)? = null,
    ) {
        if (!state.beginCommand(key)) return
        clearMessage()
        notifyChanged()
        controller.call("POST", path, body, RequestLane.ACTION) { result ->
            when (result) {
                ApiResult.Stale -> return@call
                is ApiResult.Failure -> {
                    state.finishCommand(key, null)
                    showMessage(result.failure.message, isError = true)
                }
                is ApiResult.Success -> {
                    val parsed = if (parsesState) parse(result.body) else null
                    state.finishCommand(key, parsed)
                    if (parsesState && parsed == null) {
                        showMessage(ErrorMapper.invalidResponseMessage(), isError = true)
                    } else {
                        if (successMessage != null) showMessage(successMessage, isError = false)
                        onSuccess?.invoke()
                    }
                }
            }
            notifyChanged()
            if (listener != null) pollNow()
        }
    }

    private fun showMessage(text: String, isError: Boolean) {
        message = text
        messageIsError = isError
    }

    private fun pollNow() {
        handler.removeCallbacks(pollRunnable)
        poll()
    }

    private fun poll() {
        if (listener == null || controller.currentSession() == null) return
        val token = state.beginPoll() ?: return
        controller.call("GET", path, null, RequestLane.POLL) { result ->
            when (result) {
                ApiResult.Stale -> state.finishPoll(token, null, null)
                is ApiResult.Failure -> state.finishPoll(token, null, result.failure)
                is ApiResult.Success -> state.finishPoll(token, parse(result.body), null)
            }
            notifyChanged()
            scheduleNext()
        }
    }

    private fun scheduleNext() {
        if (listener == null) return
        val delay = PollPolicy.nextDelayMs(intervalMs(state.value), state.consecutiveFailures, state.failure)
        handler.removeCallbacks(pollRunnable)
        if (delay != null) handler.postDelayed(pollRunnable, delay)
    }

    private fun notifyChanged() {
        listener?.invoke()
    }
}
