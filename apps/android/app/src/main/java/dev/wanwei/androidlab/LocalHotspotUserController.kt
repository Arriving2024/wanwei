package dev.wanwei.androidlab

import android.content.Context
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.security.MessageDigest
import java.security.SecureRandom
import java.time.Instant

/** Visible two-way-code flow. It never receives USB commands or operator offer preauthorization. */
internal class LocalHotspotUserController(context: Context, private val sessionId: String,
    private val baseline: Set<LocalHotspotFixturePolicy.Endpoint>?, private val activeLease: () -> Boolean,
    private val changed: () -> Unit) {
    private val app = context.applicationContext
    private val handler = Handler(Looper.getMainLooper())
    private val identity = P0Identity()
    private val challenge = ByteArray(16).also { SecureRandom().nextBytes(it) }.joinToString("") { "%02x".format(it.toInt() and 255) }
    private var join: LohsUserCodes.Join? = null
    @Volatile private var path: P0LocalHotspotPath? = null
    @Volatile private var stopped = false
    private var confirmedPin: String? = null
    private var transfer: P0TransferSession? = null
    private var taskCount = 0
    private var taskState = "awaiting_connection"
    private var taskRole: String? = null
    private var port: Int? = null
    private var offerPending = false
    private var latestOutcome: JSONObject? = null
    private var stopResult: Boolean? = null
    private var stopWaiter: Runnable? = null
    private val stopCallbacks = mutableListOf<(Boolean) -> Unit>()
    private var statusPersistFailed = false
    private var taskCleanupLocked = false

    fun activate(ssid: String, passphrase: String, security: Int, expiry: Instant) {
        main()
        if(join != null || stopped || !activeLease()) throw LohsUserCodes.InvalidCode()
        val candidate = LohsUserCodes.Join(sessionId, challenge, expiry.toString(), ssid, passphrase, security, identity.fingerprint)
        LohsUserCodes.encodeJoin(candidate)
        join = candidate
        taskState = "awaiting_computer_confirmation"
        publish()
    }
    fun joinCode(): String? {
        main()
        if(stopped || !activeLease()) return null
        return join?.let { runCatching { LohsUserCodes.encodeJoin(it) }.getOrNull() }
    }
    fun inspect(code: String): LohsUserCodes.Confirmation {
        main()
        if(stopped || !activeLease() || path != null) throw LohsUserCodes.InvalidCode()
        val parsed = LohsUserCodes.parseConfirmation(code, join ?: throw LohsUserCodes.InvalidCode())
        val selected = LocalHotspotFixturePolicy.select(baseline ?: throw LohsUserCodes.InvalidCode(),
            LocalHotspotFixtureLab.snapshotEndpoints() ?: throw LohsUserCodes.InvalidCode(), parsed.remoteAddress, parsed.localAddress)
            ?: throw LohsUserCodes.InvalidCode()
        if(selected.prefixLength != parsed.prefixLength) throw LohsUserCodes.InvalidCode()
        return parsed
    }
    fun confirm(code: String) {
        main()
        val parsed = inspect(code)
        val selected = LocalHotspotFixturePolicy.select(baseline!!, LocalHotspotFixtureLab.snapshotEndpoints() ?: throw LohsUserCodes.InvalidCode(),
            parsed.remoteAddress, parsed.localAddress) ?: throw LohsUserCodes.InvalidCode()
        confirmedPin = parsed.windowsPin
        path = P0LocalHotspotPath("local-wifi-user:$sessionId", selected.interfaceName, selected.address, selected.prefixLength,
            parsed.localAddress, sessionId, hash("$sessionId|$challenge|${selected.interfaceName}|${selected.address}|${selected.prefixLength}|${parsed.localAddress}|${parsed.windowsPin}"),
            SystemClock.elapsedRealtime(), userConfirmed = true)
        taskState = "paired"
        publish()
    }
    private fun livePath(): P0LocalHotspotPath? {
        val expected = path ?: return null
        if(stopped || !activeLease()) return null
        val now = LocalHotspotFixtureLab.snapshotEndpoints() ?: return null
        val selected = LocalHotspotFixturePolicy.select(baseline ?: return null, now, expected.localAddress, expected.exactPeerAddress) ?: return null
        if(selected.interfaceName != expected.interfaceName || selected.prefixLength != expected.prefixLength) return null
        return expected.copy(observedAtElapsedMs = SystemClock.elapsedRealtime())
    }
    fun start(receiver: Boolean) {
        main()
        if(livePath() == null || transfer?.busy == true || transfer?.retryLocked == true || taskCleanupLocked || taskCount >= 8) return
        lateinit var created: P0TransferSession
        created = P0TransferSession(app, identity, ::livePath) { update -> handler.post {
            if(transfer !== created) return@post
            taskState = update.state
            offerPending = update.offerPending
            update.listenPort?.let { port = it }
            if(update.finished) {
                latestOutcome = created.report(); offerPending = false
                val final = latestOutcome
                taskCleanupLocked = final == null || !final.optBoolean("socketResourcesClosed") || final.optBoolean("storageCleanupNeedsReview")
            }
            publish()
        } }
        transfer = created; taskRole = if(receiver) "receiver" else "sender"; port = null
        taskState = "starting"; offerPending = false; taskCount++
        created.startLocalHotspotUser(confirmedPin ?: return, receiver)
        publish()
    }
    fun acceptOffer(accept: Boolean) { main(); if(offerPending && !stopped && activeLease()) { transfer?.acceptOffer(accept); offerPending = false; publish() } }
    fun cancelTask() { main(); transfer?.cancel(); offerPending = false; publish() }
    fun stop(reason: String, settled: (Boolean) -> Unit) {
        main()
        stopped = true; path = null; join = null; confirmedPin = null; offerPending = false
        transfer?.cancel(reason)
        stopResult?.let { settled(it); return }
        stopCallbacks.add(settled)
        if(stopWaiter != null) return
        val deadline = SystemClock.elapsedRealtime() + 3_000
        stopWaiter = object: Runnable {
            override fun run() {
                val task = transfer
                val done = task?.busy != true
                if(done || SystemClock.elapsedRealtime() >= deadline) {
                    stopWaiter = null
                    val report = task?.report()
                    latestOutcome = report ?: latestOutcome
                    val safe = done && task?.retryLocked != true && (task == null || (report?.optString("state") == "finished" &&
                        report.optBoolean("socketResourcesClosed") && !report.optBoolean("storageCleanupNeedsReview")))
                    stopResult = safe; taskState = "stopped"; publish()
                    val callbacks = stopCallbacks.toList(); stopCallbacks.clear(); callbacks.forEach { it(safe) }
                } else handler.postDelayed(this, 50)
            }
        }.also(handler::post)
    }
    fun status(): JSONObject {
        main()
        val latest = transfer?.report() ?: latestOutcome
        return JSONObject().put("schema", "wanwei.local-wifi.user/1").put("sessionId",sessionId)
            .put("state",taskState).put("configured",path != null).put("stopped",stopped)
            .put("taskCount",taskCount).put("taskRole",taskRole ?: JSONObject.NULL)
            .put("port",port ?: JSONObject.NULL).put("offerPending",offerPending)
            .put("taskBusy",transfer?.busy == true).put("retryLocked",taskCleanupLocked || transfer?.retryLocked == true)
            .put("lastTaskId",latest?.optString("id") ?: JSONObject.NULL)
            .put("lastOutcome",latest?.optString("outcome") ?: JSONObject.NULL)
            .put("lastErrorCode",latest?.optString("errorCode") ?: JSONObject.NULL)
            .put("workerCleanupSettled",stopResult ?: JSONObject.NULL)
            .put("statusReportPersistFailed",statusPersistFailed).put("endpointSource","user_confirmed_two_way_codes")
            .put("operatorFixturePreauthorized",false).put("debugLocalHotspotFixture",false)
            .put("containsPersonalFile",false).put("fixture",P0Protocol.FIXTURE)
            .put("mloVerified",false).put("connectionCredentialsStored",false)
            .put("cleanupSource","owned_user_worker_then_owned_reservation")
    }
    private fun publish() {
        try {
            val directory = File(app.filesDir,"reports").apply { mkdirs() }
            val temporary = File(directory,"local-wifi-user-status.json.tmp")
            FileOutputStream(temporary).use { it.write(status().toString(2).toByteArray(Charsets.UTF_8)); it.fd.sync() }
            if(!temporary.renameTo(File(directory,"local-wifi-user-status.json"))) throw java.io.IOException("report_commit_failed")
        } catch (_: Exception) { statusPersistFailed = true }
        changed()
    }
    private fun main() = check(Looper.myLooper() == Looper.getMainLooper())
    private fun hash(value: String) = MessageDigest.getInstance("SHA-256").digest(value.toByteArray(Charsets.UTF_8))
        .joinToString("") { "%02x".format(it.toInt() and 255) }
}
