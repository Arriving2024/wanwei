package dev.wanwei.androidlab

import android.annotation.SuppressLint
import android.app.Activity
import android.content.Context
import android.net.wifi.MloLink
import android.net.wifi.ScanResult
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.widget.TextView
import java.util.concurrent.Executors

/** Diagnostic snapshots of the station only. No identity, location, network changes or reports. */
class RadioActivity : Activity() {
    private val ticker = Handler(Looper.getMainLooper())
    private val worker = Executors.newSingleThreadExecutor()
    private lateinit var ui: HubScreen
    private lateinit var status: TextView
    private var round = 0
    private var serial = 0

    companion object {
        fun canRequestDual(context: Context) = Build.VERSION.SDK_INT >= 36 && runCatching {
            val manager=context.applicationContext.getSystemService(WifiManager::class.java) ?: return@runCatching false
            manager.isBridgedApConcurrencySupported
        }.getOrDefault(false)
        private fun answer(value: () -> Boolean):String = runCatching {
            if(value()) "支持" else "未报告支持"
        }.getOrDefault("系统未提供")
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        ui=HubScreen(this)
        with(ui) {
            val body=start("Wi-Fi 7 多链路","只读取本机无线能力。可以在已经连接 Wi-Fi 7 路由器时打开此页。","链路实测")
            val card=card(body,16)
            label(card,"本次连接",18,text,true,0)
            status=label(card,"正在读取系统反馈…",15,accent,true,7)
            val hint=card(body,14)
            label(hint,"怎样看结果",17,text,true,0)
            label(hint,"已关联代表系统建立的链路。活跃代表至少映射了一个流量类别，不能证明每条链路都在同时传文件。")
            label(hint,"多频热点可供对方选频。Wi-Fi 7 多链路还需要对端、固件、驱动与系统共同支持。此页不修改网络，不记录名称或硬件地址。")
            label(hint,"这里显示手机连接的接入点。手机自己建立的临时热点须从接收方另行检查。",14,ice)
            action(body,"重新采样",true) { startReading() }
            action(body,"返回万维") { finish() }
        }
    }
    override fun onStart(){super.onStart();startReading()}
    override fun onStop(){round++;ticker.removeCallbacksAndMessages(null);super.onStop()}
    override fun onDestroy(){worker.shutdownNow();super.onDestroy()}
    private fun startReading(){
        ticker.removeCallbacksAndMessages(null)
        serial=0
        sample(++round)
    }
    private fun sample(g:Int){
        if(g!=round || isFinishing || isDestroyed)return
        worker.execute {
            val value=runCatching { snapshot() }.getOrDefault("系统未提供无线信息。请检查权限和 Wi-Fi 状态。")
            ticker.post {
                if(g==round && !isFinishing && !isDestroyed){
                    status.text = value + "\n第 " + (++serial) + " 次读取  ·  约每两秒刷新"
                    ticker.postDelayed({sample(g)},2_000)
                }
            }
        }
    }

    @Suppress("DEPRECATION")
    @SuppressLint("MissingPermission")
    private fun snapshot():String = buildString {
        val wifi=applicationContext.getSystemService(WifiManager::class.java)
        if (wifi==null){append("未找到 Wi-Fi 服务");return@buildString}
        if (Build.VERSION.SDK_INT>=33) appendLine("Wi-Fi 7 能力    "+answer { wifi.isWifiStandardSupported(ScanResult.WIFI_STANDARD_11BE) })
        if (Build.VERSION.SDK_INT>=31) {
            appendLine("并发热点    "+answer { wifi.isBridgedApConcurrencySupported })
            appendLine("原网与并发热点共存    "+answer { wifi.isStaBridgedApConcurrencySupported })
        }
        if (!wifi.isWifiEnabled){append("Wi-Fi 开关已关闭");return@buildString}
        val info=runCatching {wifi.connectionInfo}.getOrNull()
        if(info==null || info.supplicantState != android.net.wifi.SupplicantState.COMPLETED || info.frequency<=0) {
            append("未观察到已连接的无线网络");return@buildString
        }
        appendLine("主频率    "+info.frequency+" MHz")
        if(Build.VERSION.SDK_INT<34) { append("关联链路列表需 Android 14 或更高版本");return@buildString }
        if(info.wifiStandard!=ScanResult.WIFI_STANDARD_11BE) {
            append("本次未报告 Wi-Fi 7 协商");return@buildString
        }
        val links=runCatching { info.associatedMloLinks }.getOrNull()
        if (links==null || links.isEmpty()) {append("Wi-Fi 7 已连接，未获得关联链路列表");return@buildString}
        append("已关联 "+links.size+" 条  ·  活跃 "+links.count{it.state==MloLink.MLO_LINK_STATE_ACTIVE}+" 条")
        for(l in links.take(16)){
            val band=when(l.band) {
                ScanResult.WIFI_BAND_24_GHZ->"2.4 GHz"
                ScanResult.WIFI_BAND_5_GHZ->"5 GHz"
                ScanResult.WIFI_BAND_6_GHZ->"6 GHz"
                else -> "未知频段"
            }
            val state=when(l.state){
                MloLink.MLO_LINK_STATE_ACTIVE->"活跃"
                MloLink.MLO_LINK_STATE_IDLE->"空闲"
                else->"未确认"
            }
            append("\n"+band+"   信道 "+l.channel+"   "+state)
        }
    }
}
