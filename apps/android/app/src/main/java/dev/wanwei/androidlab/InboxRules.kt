package dev.wanwei.androidlab

import java.net.URI
import java.net.URLEncoder

/** Only a user-entered HTTPS origin. No paths, userinfo, token in URL, redirects or default cloud. */
internal object InboxRules {
    fun origin(raw:String):String {
        val uri=URI(raw.trim())
        require(uri.scheme=="https" && uri.host!=null && uri.rawUserInfo==null &&
            uri.rawQuery==null && uri.rawFragment==null && uri.rawPath in listOf("", "/") &&
            (uri.port==-1 || uri.port in 1..65535) && !uri.rawAuthority.endsWith(":"))
        return "https://" + uri.rawAuthority
    }
    fun token(raw:String):String {
        require(raw.length in 8..4096 && raw.all {it.code in 33..126})
        return raw
    }
    fun messages(chatId:String):String {
        require(chatId.length in 1..1024 && chatId !in listOf(".","..") &&
            chatId.none {it in "/\\%?#" || it.code<32 || it.code==127})
        return "/v1/chats/" + URLEncoder.encode(chatId,"UTF-8").replace("+","%20") + "/messages"
    }
    fun display(raw:String):String = raw.replace(Regex("[\\p{Cf}\\p{Cc}]")," ").trim().take(96)
}
