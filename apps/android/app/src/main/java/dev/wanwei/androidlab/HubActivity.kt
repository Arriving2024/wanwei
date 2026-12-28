package dev.wanwei.androidlab

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.content.ClipData
import android.content.ComponentName
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.net.Uri
import android.os.*
import android.provider.OpenableColumns
import android.view.*
import android.widget.*
import com.google.zxing.BarcodeFormat
import com.google.zxing.EncodeHintType
import com.google.zxing.qrcode.QRCodeWriter
import java.io.File
import java.net.Inet4Address
import java.net.InetAddress
import java.util.Locale
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

class HubActivity : Activity() {
    private lateinit var ui: HubScreen
    private val worker = Executors.newSingleThreadExecutor()
    private val handler = Handler(Looper.getMainLooper())
    private lateinit var sessionDir: File
    private var selected: Uri? = null
    private var textShare: String? = null
    private var name = ""
    private var contentType = "*/*"
    private var active = false
    @Volatile private var generation = 0
    private var highBand = false
    private var dualBand = false
    private var allowBeacon = false
    private var beacon: PocketBeacon? = null
    private var outgoing: PocketServer.Item? = null
    private var received: PocketServer.Item? = null
    private var hotspot: PocketHotspot? = null
    private var server: PocketServer? = null
    private var prompt: AlertDialog? = null
    private var waitingPermission = false
    private var isPreparing = false
    private var screenUp = false
    private var saving = false
    private var transferLabel: TextView? = null
    private var saved = false

    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        ui = HubScreen(this)
        if (Build.VERSION.SDK_INT >= 33) {
            onBackInvokedDispatcher.registerOnBackInvokedCallback(
                android.window.OnBackInvokedDispatcher.PRIORITY_DEFAULT
            ) { backFromHub() }
        }
        sessionDir = File(cacheDir,"pocket-" + UUID.randomUUID()).apply { mkdirs() }
        // Only stale, app-generated scratch data from interrupted runs. Never sweep arbitrary folders.
        val cutoff = System.currentTimeMillis() - 86_400_000L
        worker.execute {
            cacheDir.listFiles()?.filter { it.name.matches(Regex("pocket-[0-9a-f-]{36}")) &&
                it.isDirectory && it.lastModified() < cutoff }?.forEach { dir ->
                dir.listFiles()?.filter { it.name.matches(Regex("(in|out)-[0-9a-f-]{36}\\.part")) }?.forEach { it.delete() }
                dir.delete()
            }
        }
        if (intent?.action == Intent.ACTION_SEND && state == null) {
            val stream = runCatching {
                if (Build.VERSION.SDK_INT >= 33) intent.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java)
                else @Suppress("DEPRECATION") intent.getParcelableExtra<Uri>(Intent.EXTRA_STREAM)
            }.getOrNull()
            if (stream != null) {
                val readable = stream.scheme == "content" && runCatching {
                    checkUriPermission(stream, android.os.Process.myPid(), android.os.Process.myUid(),
                        Intent.FLAG_GRANT_READ_URI_PERMISSION) == PackageManager.PERMISSION_GRANTED
                }.getOrDefault(false)
                if (readable) select(stream)
                else home("分享方未授予本次读取权限，请用「选择文件」重新选择")
            }
            else {
                val shared = runCatching { intent.getStringExtra(Intent.EXTRA_TEXT) }.getOrNull()
                if (!shared.isNullOrBlank() && shared.length <= 100_000) {
                    textShare=shared; name="万维文字.txt"; contentType="text/plain"
                    home("已收到分享的文字，临时传输会生成 UTF-8 文本文件")
                } else home("这条分享不包含可用的单个文件或短文本，请重新选择")
            }
        } else home(if (state == null) "" else "页面已恢复，请重新选择需要发送的文件")
    }
    override fun onStart() { super.onStart(); screenUp = true }
    // API 33+ uses the native OnBackInvokedDispatcher registered in onCreate.
    @android.annotation.SuppressLint("GestureBackNavigation")
    @Deprecated("For Android 12L and earlier")
    override fun onBackPressed() = backFromHub()

    private fun backFromHub() {
        when {
            saving -> toast("正在写入，请完成后再返回")
            received != null && !saved -> AlertDialog.Builder(this)
                .setTitle("放弃尚未另存的文件？")
                .setMessage("返回会清除本次临时文件。要保留它，请继续另存。")
                .setNegativeButton("继续另存",null)
                .setPositiveButton("放弃并返回") { _,_ -> resetSelection() }.show()
            active || isPreparing -> { endLink(); home("已结束本次连接，请检查原 Wi-Fi") }
            saved || selected != null || textShare != null -> resetSelection()
            else -> finish()
        }
    }

    private fun resetSelection() {
        endLink()
        received?.file?.delete()
        received=null; selected=null; textShare=null; saved=false; name=""
        home()
    }
    override fun onStop() {
        screenUp = false
        if (active || isPreparing) {
            endLink()
            if (received != null) result(received, "临时连接已结束，请另存文件")
            else home("离开收发页后已结束临时连接")
        }
        super.onStop()
    }
    override fun onDestroy() {
        endLink()
        handler.removeCallbacksAndMessages(null)
        worker.execute {
            sessionDir.listFiles()?.forEach { it.delete() }
            sessionDir.delete()
        }
        worker.shutdown()
        super.onDestroy()
    }

    private fun choose() {
        try {
            @Suppress("DEPRECATION")
            startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).apply {
                type = "*/*"; addCategory(Intent.CATEGORY_OPENABLE)
            }, 1)
        } catch (_: Exception) { home("未找到可用的系统文件选择器") }
    }

    @Deprecated("Legacy platform result callback")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode,resultCode,data)
        if (resultCode != RESULT_OK || data?.data == null) return
        val uri = data.data ?: return
        if (requestCode == 1) select(uri)
        if (requestCode == 2 && uri.scheme == "content") save(uri)
    }

    private fun select(uri: Uri) {
        if (uri.scheme != "content" || uri.authority.isNullOrEmpty() || uri.authority == packageName) {
            home("只接受系统授权的单个文件，请从文件选择器重新选择")
            return
        }
        val g = ++generation
        selected = null; textShare = null
        ui.start("读取文件信息","仅查看你选中的这一份文件")
        worker.execute {
            val info = runCatching {
                val n = contentResolver.query(uri,arrayOf(OpenableColumns.DISPLAY_NAME),null,null,null)?.use {
                    if (it.moveToFirst() && it.columnCount > 0) it.getString(0) else null
                }
                val mime = contentResolver.getType(uri)?.takeIf { it.matches(Regex("[\\w.+-]+/[\\w.+-]+")) } ?: "*/*"
                PocketRules.fileName(n) to mime
            }.getOrNull()
            handler.post {
                if (generation != g || isDestroyed) return@post
                if (info == null) home("无法读取文件，请从系统文件选择器重新选择")
                else {
                    selected=uri; name=info.first; contentType=info.second
                    home()
                }
            }
        }
    }

    private fun share() {
        val uri = selected
        val send = Intent(Intent.ACTION_SEND).apply {
            type = contentType
            if (uri != null) {
                putExtra(Intent.EXTRA_STREAM, uri)
                clipData = ClipData.newRawUri("万维", uri)
                addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            } else putExtra(Intent.EXTRA_TEXT, textShare ?: return)
        }
        try {
            startActivity(Intent.createChooser(send, "选择系统分享方式").apply {
                putExtra(Intent.EXTRA_EXCLUDE_COMPONENTS, arrayOf(ComponentName(this@HubActivity, HubActivity::class.java)))
            })
        } catch (_: Exception) { home("系统未能分享此文件，请换用临时收发") }
    }

    private fun home(note: String = ""): Unit = with(ui) {
        val hasFile = selected != null || textShare != null
        val body = start(if (hasFile) "把它送到哪里？" else "面对面，直接传",
            "对方用浏览器即可收发，无需共同路由器。")
        if (note.isNotBlank()) label(body,note,15,warn,true,12)
        val send = card(body)
        label(send, if (hasFile) name else "发送文件",20,text,true,0)
        if (!hasFile) {
            label(send,"从照片、文档或下载中选择一份，也可以在其他应用里分享给万维。")
            action(send,"选择文件",true) { choose() }
        } else {
            label(send,"支持多 GiB 文件。手机先生成一次临时副本，请留出文件大小和额外 64 MiB 空间。")
            action(send,"通过临时 Wi-Fi 发送",true) { requestLink(true) }
            action(send,"打开系统分享") { share() }
            label(send,"若系统提供 Quick Share，可在分享面板中选择。能否直达 AirDrop 由机型和系统决定。",13)
            action(send,"重新选择") { choose() }
            action(send,"移除本次选择") { selected=null; textShare=null; name=""; home() }
        }
        val recv = card(body,14)
        label(recv,"接收文件",20,text,true,0)
        label(recv,"由这台手机开临时 Wi-Fi，对方扫码发送，你确认后再另存。")
        action(recv,"让对方发给我") { requestLink(false) }
        val more = card(body,14)
        label(more,"更多连接",17,text,true,0)
        action(more,"Wi-Fi 7 · 多链路实测") { startActivity(Intent(this@HubActivity,RadioActivity::class.java)) }
        action(more,"Quick Share 与 AirDrop 自测") { startActivity(Intent(this@HubActivity,NativeShareActivity::class.java)) }
        action(more,"消息中转 · 个人连接") { startActivity(Intent(this@HubActivity,InboxActivity::class.java)) }
        action(more,"打开直连实验室") { startActivity(Intent(this@HubActivity,MainActivity::class.java)) }
        label(body,"万维  " + BuildConfig.VERSION_NAME + "    ·    个人预览版",13,muted,false,20)
    }

    private var wantsSend = false
    private fun requestLink(send: Boolean) {
        wantsSend = send
        val option = CheckBox(this).apply {
            text = "优先请求 5 GHz，实际频段由系统选择"
            isChecked = highBand
            setTextColor(ui.text)
            setPadding(ui.dp(12),ui.dp(10),ui.dp(12),ui.dp(10))
        }
        val dual = CheckBox(this).apply {
            text = "实验双频热点 · 请求 2.4 和 5 GHz，实际由系统决定"
            setTextColor(ui.text)
            isChecked = dualBand
            setPadding(ui.dp(12),ui.dp(10),ui.dp(12),ui.dp(10))
        }
        dual.setOnCheckedChangeListener { _, checked -> if(checked) option.isChecked = false }
        option.setOnCheckedChangeListener { _, checked -> if(checked) dual.isChecked = false }
        val nearby = CheckBox(this).apply {
            text="允许 Windows 万维通过蓝牙发现本次连接"
            setTextColor(ui.text)
            setPadding(ui.dp(12),ui.dp(10),ui.dp(12),ui.dp(10))
        }
        val settings=LinearLayout(this).apply {
            orientation=LinearLayout.VERTICAL
            setPadding(ui.dp(14),0,ui.dp(12),0)
            addView(nearby)
            if (Build.VERSION.SDK_INT >= 36) {
                addView(option)
                if(RadioActivity.canRequestDual(this@HubActivity)) addView(dual)
            }
        }
        AlertDialog.Builder(this).setTitle("创建临时 Wi-Fi？")
            .setMessage("5 分钟内确认。传输时持续有效，两分钟无进展自动停止。双频热点供不同设备选频，不能据此认定 MLO。手机或对方可能暂时离开原 Wi-Fi，结束后请检查恢复情况。\n\n访客页使用本地 HTTP，仅有无线链路保护。请勿传送敏感文件。离开万维会结束连接。")
            .setView(settings)
            .setNegativeButton("取消",null)
            .setPositiveButton("继续") { _,_ ->
                highBand = option.isChecked
                dualBand = dual.isChecked
                allowBeacon = nearby.isChecked
                val permission = if (Build.VERSION.SDK_INT >= 33) Manifest.permission.NEARBY_WIFI_DEVICES
                    else Manifest.permission.ACCESS_FINE_LOCATION
                val ask = mutableListOf<String>()
                if (checkSelfPermission(permission) != PackageManager.PERMISSION_GRANTED) {
                    if (Build.VERSION.SDK_INT in 31..32) ask.add(Manifest.permission.ACCESS_COARSE_LOCATION)
                    ask.add(permission)
                }
                if (allowBeacon && Build.VERSION.SDK_INT >= 31) {
                    for (p in listOf(Manifest.permission.BLUETOOTH_ADVERTISE, Manifest.permission.BLUETOOTH_CONNECT))
                        if (checkSelfPermission(p)!=PackageManager.PERMISSION_GRANTED) ask.add(p)
                }
                if (ask.isEmpty()) prepare()
                else {
                    waitingPermission = true
                    requestPermissions(ask.toTypedArray(), 3)
                }
            }.show()
    }
    override fun onRequestPermissionsResult(code: Int, permissions: Array<out String>, results: IntArray) {
        super.onRequestPermissionsResult(code,permissions,results)
        if (code != 3 || !waitingPermission) return
        waitingPermission=false
        val needed = if (Build.VERSION.SDK_INT >= 33) Manifest.permission.NEARBY_WIFI_DEVICES else Manifest.permission.ACCESS_FINE_LOCATION
        if (results.isNotEmpty() && checkSelfPermission(needed)==PackageManager.PERMISSION_GRANTED) prepare()
        else home("需要附近设备权限才能创建临时网络。较早的 Android 系统还需要定位权限。")
    }

    private fun prepare() {
        if (active || isPreparing || isFinishing || isDestroyed) return
        val g = ++generation
        isPreparing = true
        val uri = selected
        val shared = textShare
        val displayName = name
        val send = wantsSend
        val body = ui.start(if(send) "准备这一份文件" else "准备接收","请保持此页打开，随时可以停止。")
        val status = ui.label(body,if(send) "正在生成文件快照和 SHA-256…" else "正在创建临时 Wi-Fi…",16,ui.accent)
        ui.action(body,"停止") { endLink(); home("已停止") }
        worker.execute {
            val f = File(sessionDir, "out-" + UUID.randomUUID() + ".part")
            try {
                val offer = if (send) {
                    val max = minOf(PocketRules.MAX_BYTES, sessionDir.usableSpace - PocketRules.RESERVE)
                    if (uri != null) {
                        val n = runCatching {
                            contentResolver.query(uri, arrayOf(OpenableColumns.SIZE), null, null, null)?.use {
                                if (it.moveToFirst() && it.columnCount > 0 && !it.isNull(0)) it.getLong(0) else -1L
                            }
                        }.getOrNull()
                        if (n != null && n >= 0 && n > max) error("NO_SPACE")
                    }
                    val input = if (uri != null) contentResolver.openInputStream(uri) else shared?.byteInputStream()
                    val digest = requireNotNull(input).use { source ->
                        var at = 0L
                        f.outputStream().use { sink ->
                            PocketRules.copy(source,sink,max=max,proceed={generation==g},progress={ bytes ->
                                val now = SystemClock.elapsedRealtime()
                                if (now - at > 200L) {
                                    at = now
                                    handler.post { if(generation == g && isPreparing) status.text="正在准备和校验  "+format(bytes) }
                                }
                            })
                        }
                    }
                    PocketServer.Item(f,displayName,digest)
                } else null
                val page = assets.open("pocket.html").use { it.readBytes() }
                handler.post {
                    if (generation != g || !screenUp || isDestroyed) { f.delete(); return@post }
                    outgoing = offer
                    isPreparing = false; active = true
                    status.text = "正在申请临时 Wi-Fi…"
                    window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON or WindowManager.LayoutParams.FLAG_SECURE)
                    hotspot = PocketHotspot(this,highBand,dualBand,
                        { network -> if (generation==g) serve(g,network,offer,page) },
                        { why -> if (generation==g) {
                            endLink()
                            if (received!=null) result(received,"临时连接已关闭，请将文件另存")
                            else home(why)
                        } })
                    hotspot!!.start()
                }
            } catch (_: Exception) {
                f.delete()
                handler.post {
                    if (generation==g) { endLink(); home("准备失败。请检查读取权限，手机需有一份完整临时副本和 64 MiB 余量") }
                }
            }
        }
    }

    private fun serve(g: Int, network: PocketHotspot.Network, offer: PocketServer.Item?, page: ByteArray) {
        val ep = network.endpoint
        val pin = PocketRules.pin()
        val incoming = File(sessionDir, "in-" + UUID.randomUUID() + ".part")
        worker.execute {
            val link = runCatching {
                PocketServer(InetAddress.getByName(ep.address) as Inet4Address, pin, page, offer, incoming,
                    { peer -> generation==g && SystemClock.elapsedRealtime() < network.clock.deadline &&
                        LocalHotspotFixturePolicy.validPeer(ep.address, ep.prefixLength, peer) },
                    { n,size,peer -> confirm(g,n,size,peer,offer!=null) && network.clock.accept(SystemClock.elapsedRealtime()) },
                    { now,size ->
                        val t = SystemClock.elapsedRealtime()
                        network.clock.progress(t, now)
                        val rate = String.format(Locale.ROOT,"%.1f MiB/s",network.clock.rate(t))
                        handler.post {
                            if (generation==g) transferLabel?.text = "正在传输  " + format(now) + " / " + format(size) + "  ·  " + rate
                        }
                    },
                    { item,why -> handler.post {
                        if (generation != g) { incoming.delete(); return@post }
                        if (offer == null && item != null) received = item
                        // Response is flushed first. Retain the Wi-Fi reservation briefly for the final TCP frames.
                        server?.close(); server=null
                        beacon?.stop(); beacon=null
                        if (item == null) { endLink(); home(why) }
                        else {
                            val t = SystemClock.elapsedRealtime()
                            val stats = if(network.clock.bytes>=1_048_576L && t-network.clock.started>=150)
                                String.format(Locale.ROOT,"   ·   本端平均 %.1f MiB/s", network.clock.rate(t)) else ""
                            result(item,why+stats)
                            handler.postDelayed({ if(generation==g) endLink() },15_000)
                        }
                    } })
            }.getOrNull()
            handler.post {
                if (generation!=g) { link?.close(); return@post }
                if (link==null) { endLink(); home("未能打开临时网卡，请检查网络权限并重试"); return@post }
                server = link
                link.start()
                try { displayLink(g,network,link.baseUrl,pin,offer) }
                catch (_: Exception) { endLink(); home("无法生成本次二维码，请重试") }
            }
        }
    }

    private fun confirm(g:Int,n:String,bytes:Long,peer:String,send:Boolean): Boolean {
        val latch=CountDownLatch(1)
        val accepted=AtomicBoolean()
        handler.post {
            if (g!=generation || !screenUp || isDestroyed || isFinishing) { latch.countDown(); return@post }
            prompt = AlertDialog.Builder(this)
                .setTitle(if (send) "允许对方取走文件？" else "接收这份文件？")
                .setMessage(n + "\n" + format(bytes) + "\n\n临时设备  " + peer + "\n请当面核对，仅接受你认识的设备。45 秒内有效。")
                .setNegativeButton("拒绝") { _,_ -> latch.countDown() }
                .setPositiveButton(if (send) "确认发送" else "接收") { _,_ -> accepted.set(true); latch.countDown() }
                .setOnCancelListener { latch.countDown() }.show()
        }
        return try { latch.await(45,TimeUnit.SECONDS) && accepted.get() && generation==g }
            finally { handler.post { if (generation==g) { prompt?.dismiss(); prompt=null } } }
    }

    private fun displayLink(g:Int, wifi:PocketHotspot.Network, url:String, pin:String, offer:PocketServer.Item?) = with(ui) {
        val body = start(if(offer!=null)"等待对方接收" else "等待对方发送",
            if (offer!=null) offer.name + "  ·  " + format(offer.digest.bytes) else "仅限一份文件，收到请求后请核对。")
        transferLabel = label(body,"等待确认",15,accent,true)
        if (allowBeacon) {
            val notice=label(body,"正在打开本次蓝牙发现…",14,ice,true,3)
            beacon=PocketBeacon(this@HubActivity) { s ->
                if (generation==g) notice.text=s
            }.also { it.start(wifi.ssid,url.substringAfterLast(':').trimEnd('/').toInt()) }
        }
        val box=card(body,10)
        val step=label(box,"",18,text,true,0)
        val qr=ImageView(this@HubActivity).apply {
            scaleType=ImageView.ScaleType.FIT_CENTER
            box.addView(this,fill(dp(186),12))
        }
        val caption=label(box,"",15,text,true)
        caption.gravity=Gravity.CENTER
        val detail=label(box,"",14)
        detail.gravity=Gravity.CENTER
        var second=false
        fun showStep() {
            step.text=if(second)"02    打开收发页" else "01    加入临时 Wi-Fi"
            qr.setImageBitmap(qrCode(if (second) url else PocketRules.wifiPayload(wifi.ssid,wifi.key,wifi.security)))
            qr.contentDescription=if (second) "收发页二维码" else "Wi-Fi 二维码"
            caption.text=if(second) "收发码   " + pin.take(4) + "  " + pin.drop(4) else wifi.ssid
            detail.text=if(second) url else "密码   " + wifi.key
        }
        showStep()
        val next=action(box,"已连上，显示第二个码",true) {}
        next.setOnClickListener {
            second=!second; showStep()
            next.text=if(second)"返回 Wi-Fi 二维码" else "已连上，显示第二个码"
        }
        val timer=label(body,"",14,muted,false,12)
        fun tick() {
            if(g!=generation || server==null) return
            val s = maxOf(0L,(wifi.clock.deadline-SystemClock.elapsedRealtime()+999)/1000)
            timer.text=if (wifi.clock.started>=0) "传输中  ·  连续两分钟无进展时自动停止"
                else String.format(Locale.ROOT,"%d 分 %02d 秒内确认  ·  请保持亮屏",s/60,s%60)
            handler.postDelayed({tick()},1000)
        }
        tick()
        action(body,"结束本次连接") { endLink(); home("已结束本次连接，请检查原 Wi-Fi 是否恢复") }
        label(body,"对方先扫码加入无互联网的临时 Wi-Fi，再扫第二个码。电脑也能手动连接后输入地址和收发码。",14)
    }

    private fun qrCode(value: String): Bitmap {
        val matrix = QRCodeWriter().encode(value,BarcodeFormat.QR_CODE,600,600,mapOf(
            EncodeHintType.CHARACTER_SET to "UTF-8", EncodeHintType.MARGIN to 4))
        val pixels = IntArray(600*600) { i -> if (matrix[i%600,i/600]) 0xff101823.toInt() else -1 }
        return Bitmap.createBitmap(pixels,600,600,Bitmap.Config.ARGB_8888)
    }

    private fun result(item:PocketServer.Item?,why:String) = with(ui) {
        val inbound=received!=null && !saved
        val body=start(if(inbound)"文件已到达" else if(saved)"已保存到所选位置" else "发送端已完成",why)
        val box=card(body)
        if(item!=null) {
            label(box,item.name,19,text,true,0)
            label(box,format(item.digest.bytes),15,accent,true)
            label(box,"SHA-256  ·  本机计算",13)
            label(box,item.digest.sha256,13).setTextIsSelectable(true)
        }
        if(inbound) {
            label(body,"当前仅存于临时目录。另存时目标还需要一份文件的空间。退出前请另存。",15,warn)
            action(body,"另存到手机",true) {
                endLink()
                try {
                    @Suppress("DEPRECATION")
                    startActivityForResult(Intent(Intent.ACTION_CREATE_DOCUMENT).apply {
                        type="application/octet-stream"; addCategory(Intent.CATEGORY_OPENABLE)
                        putExtra(Intent.EXTRA_TITLE,received!!.name)
                    },2)
                } catch (_: Exception) { toast("没有可用的文件选择器") }
            }
        }
        action(body,if(inbound)"放弃本次接收" else "返回首页",!inbound) {
            if(inbound) AlertDialog.Builder(this@HubActivity).setTitle("放弃尚未另存的文件？")
                .setPositiveButton("放弃") { _,_ -> resetSelection() }.setNegativeButton("返回",null).show()
            else resetSelection()
        }
    }

    private fun save(uri:Uri) {
        val item=received ?: return
        if (saving) return
        saving=true
        ui.start("正在另存","请保持页面打开，写入完成后会显示结果。")
        worker.execute {
            val ok=runCatching {
                item.file.inputStream().use { source ->
                    requireNotNull(contentResolver.openOutputStream(uri,"w")).use { sink ->
                        PocketRules.copy(source,sink,item.digest.bytes)==item.digest
                    }
                }
            }.getOrDefault(false)
            handler.post {
                if(isDestroyed) return@post
                saving=false
                if (ok) { saved=true; item.file.delete(); received=null }
                result(item,if(ok)"写入完成，已核对文件大小与写入流摘要" else "保存未完成，请检查剩余空间，所选位置可能留有不完整文件")
            }
        }
    }

    private fun endLink() {
        generation++
        active=false; isPreparing=false
        prompt?.dismiss(); prompt=null
        beacon?.stop(); beacon=null
        server?.close(); server=null
        hotspot?.close(); hotspot=null
        window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON or WindowManager.LayoutParams.FLAG_SECURE)
        transferLabel=null
        outgoing?.file?.delete(); outgoing=null
    }
    private fun format(n:Long) = when {
        n<1024 -> "$n B"
        n<1048576 -> String.format(Locale.ROOT,"%.1f KiB",n/1024.0)
        n<1073741824L -> String.format(Locale.ROOT,"%.2f MiB",n/1048576.0)
        else -> String.format(Locale.ROOT,"%.2f GiB",n/1073741824.0)
    }
    private fun toast(msg:String) = Toast.makeText(this,msg,Toast.LENGTH_LONG).show()
}
