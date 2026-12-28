package dev.wanwei.androidlab

import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Locale
import java.util.UUID

/** A text fixture with a code visible only in the file. Observations never identify the transport. */
internal class NativeShareCheck private constructor(
    val id:String,private val digits:String,val bytes:ByteArray
) {
    val label="Wanwei-"+id.take(8)+".txt"
    fun codeMatches(text:String) = text.length==6 && text.all{it in '0'..'9'} && text==digits
    fun sameBytes(content:ByteArray)=MessageDigest.isEqual(bytes,content)
    val hash:String by lazy {
        MessageDigest.getInstance("SHA-256").digest(bytes).joinToString(""){"%02x".format(Locale.ROOT,it.toInt() and 255)}
    }
    companion object {
        const val LIFETIME=600_000L
        fun new():NativeShareCheck {
            val id=UUID.randomUUID().toString()
            val digits=SecureRandom().nextInt(1000000).toString().padStart(6,'0')
            val bytes=("Wanwei / Nearby share verification\r\n\r\n"+
                "本次核对码   $digits\r\n\r\n"+
                "在安卓万维输入上面的 6 位数字。\r\n"+
                "请用系统分享把这份原始文本文件传回安卓设备，再在万维里选择收到的副本。\r\n"+
                "不要复制文字或编辑文件。\r\n\r\n"+
                "Sample   $id\r\n").toByteArray(Charsets.UTF_8)
            return NativeShareCheck(id,digits,bytes)
        }
        fun networkSummary(initial:Int,registered:Boolean,loss:Boolean,change:Boolean):String = when{
            initial<=0 -> "开始时未观察到已连接的 Wi-Fi"
            !registered -> "系统未提供网络事件，原连接状态未知"
            loss -> "观察到原 Wi-Fi 网络断开事件"
            change -> "观察到接入点变化"
            else -> "观察期间未收到初始 Wi-Fi 的断开事件"
        }
    }
}
