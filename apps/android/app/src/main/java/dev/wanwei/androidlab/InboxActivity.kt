package dev.wanwei.androidlab

import android.app.Activity
import android.app.AlertDialog
import android.os.*
import android.text.InputFilter
import android.view.View
import android.view.WindowManager
import android.widget.*
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.net.Proxy
import java.net.URL
import java.util.concurrent.Executors
import javax.net.ssl.HttpsURLConnection

/** Optional Beeper-compatible API client. The default screen never contacts a network.
 * This deliberately does not expose Beeper Desktop to a LAN, or store the user's token. */
class InboxActivity : Activity() {
    private lateinit var ui: HubScreen
    private val worker=Executors.newSingleThreadExecutor()
    private val main=Handler(Looper.getMainLooper())
    @Volatile private var request: HttpsURLConnection?=null
    @Volatile private var epoch=0
    private var endpoint=""
    private var key=""
    private var demo=false
    private val examples=mutableMapOf<String,MutableList<String>>()
    private class ThreadRef(val id:String,val name:String,val network:String,val group:Boolean,val merged:Boolean)
    private var chats=listOf<ThreadRef>()

    override fun onCreate(savedInstanceState:Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
        ui=HubScreen(this)
        setup()
    }
    private fun clear() {
        epoch++
        request?.disconnect()
        endpoint=""; key=""; chats=emptyList(); demo=false; examples.clear()
    }
    override fun onStop() {
        clear()
        if (!isFinishing && !isDestroyed) setup()
        super.onStop()
    }
    override fun onDestroy() {
        clear()
        worker.shutdownNow()
        main.removeCallbacksAndMessages(null)
        super.onDestroy()
    }

    private fun setup(): Unit = with(ui) {
        val body=start("把对话放在一起","通过你自己的 Beeper 服务查看会话、阅读消息和手动回复。","消息中转")
        val box=card(body)
        label(box,"个人 HTTPS 连接",18,text,true,0)
        label(box,"仅填写你信任并已配置好的服务地址和专用访问令牌。手机不能直接访问电脑的 localhost。")
        val url=input(box,"https://你的服务域名")
        val secret=input(box,"访问令牌",true)
        val status=label(box,"",14,warn)
        action(box,"查看会话",true) {
            val address=runCatching { InboxRules.origin(url.text.toString()) }.getOrNull()
            val token=runCatching { InboxRules.token(secret.text.toString().trim()) }.getOrNull()
            if(address==null || token==null) {
                status.text="请输入 HTTPS 根地址和有效令牌。不要填写路径、查询参数或平台密码。"
                return@action
            }
            AlertDialog.Builder(this@InboxActivity).setTitle("确认连接到你的服务")
                .setMessage(address + "\n\n令牌将发送给上方服务器，可用于访问你的聊天。请确认这是你管理或信任的地址。\n\n万维不保存令牌和消息。离开页面进入后台会断开。")
                .setNegativeButton("取消",null)
                .setPositiveButton("确认连接") { _,_ ->
                    secret.text.clear(); endpoint=address; key=token; demo=false; loadChats()
                }.show()
        }
        label(body,"还没有服务？先用虚构会话体验，消息仅在当前页面内显示。",14,muted,false,18)
        action(body,"离线体验") {
            secret.text.clear()
            demo=true
            chats=listOf(ThreadRef("demo1","林晓","Telegram",false,false),
                ThreadRef("demo2","周末影像小组","微信",true,false),
                ThreadRef("demo3","June","Instagram",false,false))
            showList()
        }
        label(body,"原平台仍有自己的登录与授权要求。请勿把电脑本地接口直接暴露到公网。",13)
        action(body,"返回收发") { finish() }
    }

    private fun loadChats() {
        if (demo) { showList(); return }
        api("/v1/chats?limit=50",null,{ setupAfterError(it) }) { data ->
            val array=data.getJSONArray("items")
            chats=(0 until minOf(50,array.length())).mapNotNull { i ->
                val c=array.optJSONObject(i) ?: return@mapNotNull null
                val id=c.optString("id")
                if(runCatching { InboxRules.messages(id) }.isFailure) return@mapNotNull null
                ThreadRef(id,InboxRules.display(c.optString("title")).ifBlank { "未命名会话" },
                    InboxRules.display(c.optString("network")).ifBlank { "其他平台" },
                    c.optString("type")!="single",!c.isNull("merge") || c.optJSONObject("mergedChat")!=null ||
                        c.optJSONObject("mergedChatInfo")!=null || !c.isNull("mergedIntoChatID") ||
                        c.optJSONObject("merged")!=null)
            }
            showList()
        }
    }
    private fun setupAfterError(reason:String) {
        clear(); setup()
        Toast.makeText(this,reason,Toast.LENGTH_LONG).show()
    }
    private fun showList(): Unit = with(ui) {
        val body=start(if(demo)"离线示例" else "最近的会话",
            if(demo)"以下均为虚构会话，回复不会发出。" else "已连接 " + endpoint + "  ·  最多显示最近 50 个会话","消息中转")
        action(body,if(demo)"退出体验" else "断开并清空") { clear(); setup() }
        if(!demo) action(body,"刷新会话") { loadChats() }
        if(chats.isEmpty()) label(body,"没有可显示的会话。")
        chats.forEach { c ->
            val channel=c.network + if (c.group) "  ·  群聊或其他" else "  ·  私聊"
            action(body,channel+"\n"+c.name) { open(c) }
        }
    }
    private fun open(c:ThreadRef) {
        if(demo) {
            val hello=when(c.id) {
                "demo1"->"林晓    这周的拍摄素材带来了吗？"
                "demo2"->"阿岚    一会儿碰面，用万维把原片传一下。"
                else->"June    这张照片的颜色很好看。"
            }
            conversation(c,listOf(hello)+examples[c.id].orEmpty(),"")
            return
        }
        api(InboxRules.messages(c.id)+"?limit=30",null,{ conversation(c,emptyList(),it,false) }) { result ->
            val items=result.getJSONArray("items")
            val lines=(0 until minOf(30,items.length())).mapNotNull { i -> items.optJSONObject(i) }
                .sortedBy { it.optString("timestamp") }.map { m ->
                    val author=if(m.optBoolean("isSender",false)) "我" else InboxRules.display(
                        if(m.isNull("senderName")) "" else m.optString("senderName")).ifBlank { "对方" }
                    val msg=if(m.isNull("text")) "" else m.optString("text")
                    author + "    " + msg.take(4000).ifBlank { "［非文本消息］" }
                }
            conversation(c,lines,"")
        }
    }
    private fun conversation(c: ThreadRef,lines:List<String>,note:String,allow:Boolean=true): Unit = with(ui) {
        val body=start(c.name,(if(demo)"离线示例  ·  " else "") + c.network + if(c.group)"  ·  群聊或其他" else "  ·  私聊","消息中转")
        action(body,"返回会话列表") { showList() }
        if(!demo) action(body,"刷新消息") { open(c) }
        if(note.isNotEmpty()) label(body,note,15,warn,true)
        if(allow && !c.merged) {
            val box=card(body)
            val draft=input(box, if(demo)"体验文字回复" else "输入文字回复")
            draft.filters=arrayOf(InputFilter.LengthFilter(2000))
            action(box,if(demo)"仅添加到示例" else "核对后发送",true) {
                val msg=draft.text.toString().trim()
                if(msg.isEmpty()) return@action
                if(demo) {
                    examples.getOrPut(c.id){ mutableListOf() }.add("我    $msg")
                    open(c); return@action
                }
                val summary = c.network + "  ·  " + c.name + (if(c.group) "（群聊或其他）" else "（私聊）")
                AlertDialog.Builder(this@InboxActivity)
                    .setTitle("确认发出真实消息？")
                    .setMessage(summary+"\n\n"+msg)
                    .setNegativeButton("取消",null)
                    .setPositiveButton("发送一次") { _,_ ->
                        api(InboxRules.messages(c.id),JSONObject().put("text",msg).toString(),
                            { conversation(c,lines,"提交结果未确认，请先刷新核对。不会自动重发。",false) }) {
                            check(!it.isNull("pendingMessageID") && it.getString("pendingMessageID").isNotBlank())
                            conversation(c,lines,"已提交给服务，请刷新查看。尚未确认送达。",false)
                        }
                    }.show()
            }
        } else if(c.merged) label(body,"合并会话仅供查看，请在原客户端核对发送渠道。",14,warn)
        lines.forEach { line -> label(card(body,10),line,16,text,false,0) }
        if(lines.isEmpty()&&allow) label(body,"此会话暂无消息。")
    }

    private fun api(path:String,body:String?,failed:(String)->Unit,success:(JSONObject)->Unit) {
        val serial=++epoch
        val url=URL(endpoint+path)
        val auth=key
        val root=ui.start(if(body==null)"读取会话中…" else "正在提交一次…","仅连接你确认的服务，不自动重试。","消息中转")
        ui.action(root,"断开并清空") { clear(); setup() }
        worker.execute {
            val response=runCatching {
                check(serial==epoch)
                val conn=url.openConnection(Proxy.NO_PROXY) as HttpsURLConnection
                request=conn
                try {
                    conn.connectTimeout=6000; conn.readTimeout=12000
                    conn.useCaches=false; conn.instanceFollowRedirects=false
                    conn.setRequestProperty("Authorization","Bearer $auth")
                    conn.setRequestProperty("Accept","application/json")
                    check(serial==epoch)
                    if(body!=null) {
                        val bytes=body.toByteArray()
                        conn.requestMethod="POST"; conn.doOutput=true
                        conn.setFixedLengthStreamingMode(bytes.size)
                        conn.setRequestProperty("Content-Type","application/json; charset=utf-8")
                        conn.outputStream.use { it.write(bytes) }
                    }
                    check(conn.responseCode in 200..299)
                    val buffer=ByteArrayOutputStream()
                    conn.inputStream.use { PocketRules.copy(it,buffer,max=4_194_304,proceed={serial==epoch}) }
                    JSONObject(buffer.toString("UTF-8"))
                } finally { conn.disconnect(); request=null }
            }
            main.post {
                if(serial!=epoch||isDestroyed||isFinishing) return@post
                try { success(response.getOrThrow()) }
                catch (_:Exception) { failed("未能读取会话，请确认 HTTPS 证书、服务地址、令牌及权限") }
            }
        }
    }
}
