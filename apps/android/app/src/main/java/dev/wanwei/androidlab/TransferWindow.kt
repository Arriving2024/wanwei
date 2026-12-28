package dev.wanwei.androidlab

/** A request can extend pairing only once, after local consent.
 * A stalled file cannot be kept alive by unrelated HTTP requests. */
internal class TransferWindow(val readyAt: Long) {
    @Volatile var deadline = readyAt + PocketRules.WINDOW_MS
        private set
    @Volatile var started = -1L
        private set
    @Volatile var bytes = 0L
        private set

    @Synchronized fun accept(now: Long): Boolean {
        if (now !in readyAt until deadline || started >= 0) return false
        deadline = now + PocketRules.IDLE_MS
        started = now
        return true
    }
    @Synchronized fun progress(at: Long, transferred: Long) {
        if (started < 0 || at < started || at >= deadline || transferred !in (bytes+1)..PocketRules.MAX_BYTES) return
        bytes = transferred
        deadline = maxOf(deadline, at + PocketRules.IDLE_MS)
    }
    fun rate(at: Long): Double = if (started >= 0 && at > started)
        bytes.toDouble() * 1000 / 1048576 / (at-started) else 0.0
}
