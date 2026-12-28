package dev.wanwei.androidlab

import android.app.Activity
import android.content.ClipData
import android.content.ComponentName
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.provider.Settings
import android.text.InputFilter
import android.text.InputType
import android.widget.CheckBox
import android.widget.TextView
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

/** Unprivileged test. The user chooses the vendor's share target and observes both OS prompts. */
class NativeShareActivity:Activity() {
    private lateinit var ui:HubScreen
    private val main=Handler(Looper.getMainLooper())
    private val worker=Executors.newSingleThreadExecutor()
    private var sample:NativeShareCheck?=null
    private var observer:WifiObservation?=null
    private var status:TextView?=null
    private var info:TextView?=null
    private var time:TextView?=null
    private var until=0L
    private var entered=false
    private var equal=false
    private var launched=false
    private var attested=false
    private var summary=""
    private var effective=false
    private val busy=AtomicBoolean(false)

    override fun onCreate(savedInstanceState:Bundle?) {
        super.onCreate(savedInstanceState)
        ui=HubScreen(this)
        intro(if(savedInstanceState!=null)"旧测试已停止，请生成新的样本。" else "")
    }
    private fun intro(note:String)=with(ui){
        val body=start("试试系统能否互传","只使用系统分享面板。对方使用 iPhone 或 iPad 自带的隔空投送。","原生互通自测")
        if(note.isNotBlank())label(body,note,15,warn,true)
        val box=card(body)
        label(box,"开始前",18,text,true,0)
        label(box,"两边开启蓝牙和 Wi-Fi。苹果端把隔空投送设为「所有人，10 分钟」。如要检查保网，请先连接原 Wi-Fi。")
        label(box,"在这台设备的快捷设置或系统设置中找「Quick Share」或「快速分享」。厂商的分享入口可能不同。")
        val wifi=getSystemService(WifiManager::class.java)
        val enabled=runCatching{wifi?.isWifiEnabled}.getOrNull()
        val aware=packageManager.hasSystemFeature(PackageManager.FEATURE_WIFI_AWARE)
        label(box,"Wi-Fi  "+when(enabled){true->"已开启";false->"已关闭";null->"未知"}+
            "    ·    Aware  "+if(aware)"系统已声明" else "系统未声明",14,ice,true)
        label(box,"这些信息不能判定能否隔空投送。即使有 Quick Share，仍要测试对方是否在原生列表出现。",14)
        action(body,"生成样本并打开系统分享",true){begin()}
        action(body,"打开系统设置") {runCatching{startActivity(Intent(Settings.ACTION_SETTINGS))}}
        label(body,"只分享万维新生成的小文本，不读取照片和通讯录。测试只在本次进程内保留，最多观察 10 分钟。未找到 Quick Share 可返回首页用临时 Wi-Fi。",14)
        action(body,"返回附近收发"){finish()}
    }

    private fun begin(){
        if(sample!=null)return
        val f=NativeShareCheck.new()
        sample=f
        ShareCheckProvider.open(f)
        until=SystemClock.elapsedRealtime()+NativeShareCheck.LIFETIME
        entered=false;equal=false;attested=false;launched=false;effective=true
        observer=runCatching{WifiObservation(this,main).also{it.start()}}.getOrNull()
        main.post(ticker)
        draw(f)
        share(f)
    }
    private fun share(f:NativeShareCheck) {
        if(!live(f))return
        val uri=ShareCheckProvider.uri(f.id)
        val target=Intent(Intent.ACTION_SEND).apply{
            type="text/plain"
            putExtra(Intent.EXTRA_STREAM,uri)
            clipData=ClipData.newRawUri(f.label,uri)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        try{
            val pick=Intent.createChooser(target,"请选择系统 Quick Share").apply{
                putExtra(Intent.EXTRA_EXCLUDE_COMPONENTS,arrayOf(ComponentName(this@NativeShareActivity,HubActivity::class.java)))
            }
            startActivity(pick)
            launched=true
        }catch(_:Exception){status?.text="未能打开系统分享。请检查系统后再试。"}
    }
    private fun live(f:NativeShareCheck)=sample===f&&effective&&SystemClock.elapsedRealtime()<until
    private fun draw(f:NativeShareCheck)=with(ui){
        val body=start("核对收发结果",f.label+"    ·    "+f.bytes.size+" 字节","原生互通自测")
        time=label(body,"",14,ice,true)
        val a=card(body,12)
        label(a,"01    安卓发给苹果",18,text,true,0)
        label(a,"在系统面板选择 Quick Share，再选择苹果设备。对方接受并打开文本，把文件里的 6 位核对码填在下面。",14)
        val digits=input(a,"6 位核对码").apply{
            inputType=InputType.TYPE_CLASS_NUMBER
            filters=arrayOf(InputFilter.LengthFilter(6))
        }
        val msg=label(a,"",14,accent,true)
        action(a,"核对样本",true){
            if(live(f)){
                entered=entered||f.codeMatches(digits.text.toString().trim())
                msg.text=if(entered)"样本核对码一致" else "核对码不同，请检查本轮文件"
                digits.text.clear();refresh()
            }
        }
        action(a,"重新打开系统分享"){share(f)}
        val b=card(body,14)
        label(b,"02    让苹果发回原件",18,text,true,0)
        label(b,"在安卓系统 Quick Share 打开接收模式。在苹果「文件」中长按原件，选「共享 → 隔空投送」。在安卓接收后选择这份副本。",14)
        action(b,"选择安卓收到的文件",true){
            if(live(f)&&!busy.get())try{
                @Suppress("DEPRECATION")
                startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).apply{
                    type="*/*";addCategory(Intent.CATEGORY_OPENABLE)
                },7)
            }catch(_:Exception){status?.text="未能打开文件选择器。"}
        }
        status=label(b,"尚未选择返回的文件",14,ice,true)
        val choices=CheckBox(this@NativeShareActivity).apply {
            text="我确认双向都用了系统 Quick Share 和隔空投送"
            setTextColor(ui.text);textSize=14f
            setOnCheckedChangeListener{_,on->attested=on;refresh()}
        }
        body.addView(choices,fill(top=12))
        info=label(body,"",15,accent,true,12)
        label(body,"文件一致仅说明内容相同。万维看不到系统实际用了哪一种协议，也不能据此确认互联网持续可用。",13)
        action(body,"结束并查看本次结果"){complete(f)}
        action(body,"退出自测"){finish()}
        refresh()
    }
    private fun refresh(){
        info?.text=listOf(if(entered)"核对码一致" else "核对码未验证",if(equal)"文件一致" else "原件未验证",
            if(attested)"本人确认系统路径" else "系统路径未确认").joinToString("   ·   ")
    }
    @Deprecated("Legacy platform result callback")
    override fun onActivityResult(requestCode:Int,resultCode:Int,data:Intent?){
        super.onActivityResult(requestCode,resultCode,data)
        val f=sample?:return
        if(requestCode!=7||resultCode!=RESULT_OK||!live(f))return
        val uri=data?.data?:return
        if(uri.scheme!="content"||uri.authority==ShareCheckProvider.uri(f.id).authority){
            status?.text="请从下载或收件文件夹里选择收到的副本。";return
        }
        if(!busy.compareAndSet(false,true))return
        status?.text="正在核对…"
        worker.execute{
            val matches=runCatching{
                val out=ByteArrayOutputStream()
                requireNotNull(contentResolver.openInputStream(uri)).use {
                    PocketRules.copy(it,out,max=f.bytes.size.toLong())
                }
                f.sameBytes(out.toByteArray())
            }.getOrDefault(false)
            main.post{
                busy.set(false)
                if(!live(f)||isDestroyed)return@post
                equal=matches
                status?.text=if(matches)"逐字节核验通过，SHA-256 一致" else "内容不一致或无法读取，请选择本轮原件"
                refresh()
            }
        }
    }

    private val ticker=object:Runnable{
        override fun run(){
            val f=sample?:return
            if(!live(f)){complete(f);return}
            val left=(until-SystemClock.elapsedRealtime()+999)/1000
            time?.text="样本剩余  "+left/60+" 分 "+left%60+" 秒"
            if(isFinishing||isDestroyed)return
            runCatching{observer?.sample("system_share")}
            main.postDelayed(this,1000)
        }
    }
    private fun stop(f:NativeShareCheck):JSONObject?{
        if(!effective)return null
        effective=false
        main.removeCallbacks(ticker)
        ShareCheckProvider.remove(f.id)
        runCatching{revokeUriPermission(ShareCheckProvider.uri(f.id),Intent.FLAG_GRANT_READ_URI_PERMISSION)}
        val stats=runCatching{observer?.stop()}.getOrNull()
        observer=null
        return stats
    }
    private fun complete(f:NativeShareCheck){
        if(!effective)return
        val net=stop(f)
        val wifi=if(net==null)"未获得本次系统网络事件" else NativeShareCheck.networkSummary(
            net.optInt("baselineNetworkCount"),net.optBoolean("networkCallbackRegistered"),
            net.optBoolean("baselineWifiNetworkLossEventObserved"),
            net.optBoolean("baselineNetworkApChangeEventObserved")||net.optInt("changedApSamples")>0)
        sample=null
        summary=listOf(
            "万维 "+BuildConfig.VERSION_NAME+"   /   原生分享自测",
            "分享面板    "+if(launched)"已请求打开" else "未打开",
            "样本核对码    "+if(entered)"一致" else "未验证",
            "返回文件    "+if(equal)"逐字节一致" else "未验证通过",
            "双向系统路径    "+if(attested)"本人确认" else "未确认",
            "原网络    "+wifi,
            "实际协议与连续互联网状态均未自动验证"
        ).joinToString("\n")
        with(ui){
            val body=start(if(entered&&equal)"样本往返核对一致" else "自测已结束","以下结果仅用于这一次核对。","原生互通自测")
            label(card(body),summary,15,text,true,0).setTextIsSelectable(true)
            label(body,"长按可复制结果。没有记录对方名称、网络名称或文件内容。请在系统设置中恢复你希望的可见范围。",14)
            action(body,"再试一次",true){intro("")}
            action(body,"返回附近收发"){finish()}
        }
    }
    override fun onDestroy(){
        sample?.let{stop(it)}
        main.removeCallbacksAndMessages(null)
        worker.shutdownNow()
        super.onDestroy()
    }
}
