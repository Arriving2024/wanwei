package dev.wanwei.androidlab

import java.io.InputStream
import java.io.OutputStream
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import java.util.Locale

/** Protocol shared by the short-lived Android sender, browser and Windows client. */
internal object PocketRules {
    // All protocol peers, including browser File.size, must represent the count exactly.
    const val MAX_BYTES = 9_007_199_254_740_991L
    const val RESERVE = 64L * 1024 * 1024
    const val IDLE_MS = 120_000L
    fun fits(bytes: Long, usable: Long) = usable >= RESERVE && bytes in 0..minOf(MAX_BYTES, usable - RESERVE)
    fun disposition(raw: String): String {
        val name = fileName(raw)
        val safe = name.toByteArray(Charsets.UTF_8).joinToString("") {
            val c = it.toInt() and 255
            if (c in 48..57 || c in 65..90 || c in 97..122 || c.toChar() in "-._") c.toChar().toString()
            else "%%%02X".format(Locale.ROOT, c)
        }
        val fallback = name.replace('%','_')
        return "attachment; filename=\"$fallback\"; filename*=UTF-8''" + safe
    }
    const val WINDOW_MS = 300_000L
    private val random = SecureRandom()
    private val badChars = Regex("""[\p{C}<>:"/\\|?*]""")
    private val device = Regex("""(?i)^(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³])\s*(\..*)?$""")
    fun pin(): String = random.nextInt(100_000_000).toString().padStart(8, '0')
    fun fileName(raw: String?): String {
        val name = raw.orEmpty().replace(badChars, "_").trim().trim('.',' ')
        if (name.isBlank() || device.matches(name) || name.toByteArray().size > 200) return "Wanwei-file.bin"
        return name
    }
    fun nameHeader(name: String) = Base64.getUrlEncoder().withoutPadding().encodeToString(fileName(name).toByteArray())
    fun fromHeader(value: String?): String {
        require(value != null && value.matches(Regex("[A-Za-z0-9_-]{1,300}")))
        val bytes = Base64.getUrlDecoder().decode(value)
        val name = bytes.toString(Charsets.UTF_8)
        require(name.toByteArray().contentEquals(bytes))
        return fileName(name)
    }
    fun wifiPayload(ssid: String, password: String, security: Int): String {
        require(LocalHotspotSafety.usableCredentials(ssid,password,security))
        fun escape(v: String) = buildString {
            v.forEach { if (it in "\\;,:\"") append('\\'); append(it) }
        }
        val type = if (security == 3) "SAE" else "WPA"
        return "WIFI:T:$type;S:" + escape(ssid) + ";P:" + escape(password) + ";;"
    }
    data class Copy(val bytes: Long, val sha256: String)
    fun copy(input: InputStream, output: OutputStream, expected: Long? = null, max: Long = MAX_BYTES,
             proceed: () -> Boolean = { true }, progress: (Long) -> Unit = {}): Copy {
        require(max in 0..MAX_BYTES && (expected == null || expected in 0..max))
        val hash = MessageDigest.getInstance("SHA-256")
        val buffer = ByteArray(64 * 1024)
        var total = 0L
        while (expected == null || total < expected) {
            check(proceed()) { "CANCELLED" }
            val count = input.read(buffer, 0, minOf(buffer.size.toLong(), (expected ?: (max + 1)) - total).toInt())
            if (count < 0) break
            check(count > 0)
            total += count
            require(total <= max) { "TOO_LARGE" }
            hash.update(buffer, 0, count)
            output.write(buffer, 0, count)
            progress(total)
        }
        check(proceed() && (expected == null || expected == total)) { "INTERRUPTED" }
        output.flush()
        return Copy(total, hash.digest().joinToString("") { "%02x".format(Locale.ROOT, it.toInt() and 255) })
    }
}
