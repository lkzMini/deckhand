package com.deckhand.app.core

/** A failed request, already mapped to user-facing text. */
data class ApiFailure(val message: String, val stopsPolling: Boolean = false)

sealed class ApiResult {
    data class Success(val body: String) : ApiResult()
    data class Failure(val failure: ApiFailure) : ApiResult()

    /** The session or address changed while the request was in flight. */
    object Stale : ApiResult()
}

object PollPolicy {
    private const val MAX_DELAY_MS = 15_000L

    /** Slows down while the PC does not answer. Null means wait for an explicit refresh. */
    fun nextDelayMs(intervalMs: Long, consecutiveFailures: Int, failure: ApiFailure?): Long? = when {
        failure?.stopsPolling == true -> null
        consecutiveFailures <= 0 -> intervalMs
        else -> minOf(MAX_DELAY_MS, intervalMs shl minOf(consecutiveFailures, 4))
    }
}

/**
 * Latest value of something polled from the PC, combined with commands that change it.
 *
 * A poll that overlaps a command may carry the state from before the command, so its result is
 * dropped. After a failure the last value is kept but marked [stale] so it is not shown as live.
 */
class LiveState<T : Any> {
    private val busy = LinkedHashSet<String>()
    private var generation = 0L

    var value: T? = null
        private set
    var failure: ApiFailure? = null
        private set
    var consecutiveFailures = 0
        private set
    var polling = false
        private set

    val stale: Boolean
        get() = failure != null

    val busyKeys: Set<String>
        get() = busy.toSet()

    /** Returns a token for [finishPoll], or null when a poll is already in flight. */
    fun beginPoll(): Long? {
        if (polling) return null
        polling = true
        return generation
    }

    /** Applies a poll result. Exactly one of [value] and [failure] is expected. */
    fun finishPoll(token: Long, value: T?, failure: ApiFailure?): Boolean {
        polling = false
        if (token != generation) return false
        if (failure != null || value == null) {
            this.failure = failure ?: ApiFailure(ErrorMapper.invalidResponseMessage())
            consecutiveFailures++
        } else {
            setValue(value)
        }
        return true
    }

    fun beginCommand(key: String): Boolean {
        if (!busy.add(key)) return false
        generation++
        return true
    }

    fun finishCommand(key: String, newValue: T?) {
        busy.remove(key)
        generation++
        if (newValue != null) setValue(newValue)
    }

    fun reset() {
        generation++
        busy.clear()
        value = null
        failure = null
        consecutiveFailures = 0
    }

    private fun setValue(newValue: T) {
        value = newValue
        failure = null
        consecutiveFailures = 0
    }
}
