package dev.wanwei.androidlab

import java.security.MessageDigest
import java.util.Locale

/** The BLE service-data field is 28 bytes inclusive of length, type and 128-bit UUID.
 * This is an untrusted match hint for visible WLAN names only. It never establishes trust. */
internal object PocketHint {
    const val SERVICE="9566c0b7-fc42-4eb2-bddb-f2c51833f420"
    fun encode(ssid:String,port:Int):ByteArray {
        require(ssid.toByteArray().size in 1..32 && port in 1024..65535)
        val prefix=byteArrayOf(1,0,(port ushr 8).toByte(),port.toByte())
        val digest=MessageDigest.getInstance("SHA-256").digest(prefix+ssid.toByteArray())
        return prefix+digest.copyOf(6)
    }
    fun tag(bytes:ByteArray):String=bytes.slice(4..5).joinToString(""){"%02X".format(Locale.ROOT,it.toInt() and 255)}
}
