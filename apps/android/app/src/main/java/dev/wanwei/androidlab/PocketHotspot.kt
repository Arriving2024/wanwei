package dev.wanwei.androidlab

import android.annotation.SuppressLint
import android.content.Context
import android.net.wifi.SoftApConfiguration
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.util.SparseIntArray
import java.util.UUID
import java.util.concurrent.Executor

/** Holds exactly one public local-only reservation. No tethering, stored profile, or fallback to LAN. */
internal class PocketHotspot(
    context: Context,
    private val highBand: Boolean,
    private val dualBand: Boolean,
    private val ready: (Network) -> Unit,
    private val error: (String) -> Unit
) {
    class Network(val ssid: String, val key: String, val security: Int,
                  val endpoint: LocalHotspotFixturePolicy.Endpoint, val clock: TransferWindow)
    private val manager = context.applicationContext.getSystemService(WifiManager::class.java)
    private val handler = Handler(Looper.getMainLooper())
    private val gate = DirectPairingSession.radioGate
    private val token = "pocket-" + UUID.randomUUID()
    private var held = false
    private var pending = false
    private var closed = false
    private var reservation: WifiManager.LocalOnlyHotspotReservation? = null
    private var baseline = emptySet<LocalHotspotFixturePolicy.Endpoint>()
    private var endpoint: LocalHotspotFixturePolicy.Endpoint? = null
    private var setupDeadline = 0L
    private lateinit var clock: TransferWindow
    private fun now() = SystemClock.elapsedRealtime()

    private val callback = object : WifiManager.LocalOnlyHotspotCallback() {
        override fun onStarted(r: WifiManager.LocalOnlyHotspotReservation) {
            pending = false
            if (closed || reservation != null) {
                if (r !== reservation) releaseOwned(r)
                if (closed) releaseGate()
                return
            }
            reservation = r
            if (now() >= setupDeadline) return fail("创建网络超时，请重试")
            val credentials = try { read(r) } catch (_: Exception) { null }
                ?: return fail("系统没有提供符合要求的临时 Wi-Fi 密码")
            clock = TransferWindow(now())
            locate(credentials)
        }
        override fun onStopped() { pending = false; if (closed) releaseGate() else fail("系统结束了临时 Wi-Fi，请重新连接") }
        override fun onFailed(reason: Int) {
            pending = false
            if (closed) { releaseGate(); return }
            fail(when (reason) {
                ERROR_NO_CHANNEL -> "没有可用信道，请关闭优先 5 GHz 后重试"
                ERROR_INCOMPATIBLE_MODE -> "Wi-Fi 模式冲突，请检查个人热点或其他直连任务"
                ERROR_TETHERING_DISALLOWED -> "设备策略限制了临时 Wi-Fi"
                else -> "系统未能创建临时网络，请检查 Wi-Fi、定位开关和附近设备权限"
            })
        }
    }

    @SuppressLint("MissingPermission")
    fun start() {
        check(Looper.myLooper() == Looper.getMainLooper())
        if (closed || held) return
        val wifi = manager ?: return fail("系统没有 Wi-Fi 服务")
        baseline = LocalHotspotFixtureLab.snapshotEndpoints() ?: return fail("无法读取网络接口")
        if (!gate.acquire(token)) return fail("已有无线任务，或前次清理尚未确认。请先结束原任务")
        held = true
        setupDeadline = now() + 20_000
        handler.postDelayed({ if (!closed && endpoint == null) fail("未能确认专用网络，已停止本次创建") }, 20_000)
        try {
            pending = true
            if ((highBand || dualBand) && Build.VERSION.SDK_INT >= 36) {
                if (dualBand && !wifi.isBridgedApConcurrencySupported) {
                    pending = false
                    return fail("系统未报告双频热点能力，请改用系统选频")
                }
                val channels = SparseIntArray().apply {
                    if (dualBand) put(SoftApConfiguration.BAND_2GHZ, 0)
                    put(SoftApConfiguration.BAND_5GHZ, 0)
                }
                wifi.startLocalOnlyHotspotWithConfiguration(
                    SoftApConfiguration.Builder().setChannels(channels).build(),
                    Executor { handler.post(it) }, callback)
            } else {
                // Use a separate Handler. Do not remove late platform callbacks when our UI stops.
                wifi.startLocalOnlyHotspot(callback, Handler(Looper.getMainLooper()))
            }
        } catch (_: SecurityException) {
            pending = false
            fail("请允许附近设备，并检查系统定位开关是否已开启")
        } catch (_: Exception) {
            pending = false
            fail("系统拒绝本次请求，请检查热点占用或改用系统选频")
        }
    }

    @Suppress("DEPRECATION")
    private fun read(r: WifiManager.LocalOnlyHotspotReservation): Triple<String,String,Int>? {
        if (Build.VERSION.SDK_INT < 30) {
            val c = r.wifiConfiguration ?: return null
            val ssid = c.SSID?.removeSurrounding("\"")
            val key = c.preSharedKey?.removeSurrounding("\"")
            if (!c.allowedKeyManagement.get(android.net.wifi.WifiConfiguration.KeyMgmt.WPA_PSK) ||
                !LocalHotspotSafety.usableCredentials(ssid,key,1)) return null
            return Triple(ssid!!,key!!,1)
        }
        val c = r.softApConfiguration
        val ssid = if (Build.VERSION.SDK_INT >= 33) c.wifiSsid?.bytes?.let { b ->
            b.toString(Charsets.UTF_8).takeIf { it.toByteArray().contentEquals(b) }
        } else c.ssid
        if (!LocalHotspotSafety.usableCredentials(ssid,c.passphrase,c.securityType)) return null
        return Triple(ssid!!,c.passphrase!!,c.securityType)
    }

    private fun locate(c: Triple<String,String,Int>) {
        if (closed) return
        val candidates = LocalHotspotFixtureLab.snapshotEndpoints()?.minus(baseline)
            ?: return fail("读取临时网卡失败，请重试")
        if (candidates.size > 1) return fail("发现多条新网络，为避免把文件分享到其他网络，已停止")
        val e = candidates.singleOrNull()
        if (e == null) {
            if (now() >= setupDeadline) return fail("临时 Wi-Fi 没有分配可用地址")
            handler.postDelayed({ locate(c) }, 300)
            return
        }
        // Never bind an existing station interface that merely acquired a different IPv4 address.
        if (baseline.any { it.interfaceName == e.interfaceName || it.address == e.address } ||
            e.prefixLength !in 8..30) return fail("无法区分原网络和临时网络，已停止")
        endpoint = e
        ready(Network(c.first,c.second,c.third,e,clock))
        watch()
    }

    private fun watch() {
        val e = endpoint ?: return
        if (closed) return
        if (now() >= clock.deadline) return fail(if(clock.started>=0) "两分钟无传输进展，已结束" else "收发邀请到期，请重新开启")
        if (!LocalHotspotFixturePolicy.stillPresent(e,LocalHotspotFixtureLab.endpoints()))
            return fail("临时 Wi-Fi 已变化，未切换到其他网络")
        handler.postDelayed(::watch, 1000)
    }

    private fun releaseOwned(r: WifiManager.LocalOnlyHotspotReservation) {
        try { r.close() } catch (_: Exception) { gate.latchUncertain() }
    }
    private fun fail(reason: String) {
        if (closed) return
        close()
        error(reason)
    }
    private fun releaseGate() {
        if (held) { gate.release(token, false); held = false }
    }
    fun close() {
        if (closed) return
        closed = true
        // Public API has no cancellation of a pending request. A late callback still owns cleanup.
        reservation?.let(::releaseOwned)
        reservation = null
        endpoint = null
        if (held && pending) {
            // Keep the global gate until the platform reports the pending request's outcome.
            handler.postDelayed({ if (held) { gate.release(token, true); held = false } }, 20_000)
        } else releaseGate()
    }
}
