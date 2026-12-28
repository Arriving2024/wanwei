package dev.wanwei.androidlab

import java.nio.ByteBuffer
import java.nio.charset.CodingErrorAction
import java.time.Instant
import java.util.Base64
import java.util.UUID

/** Flat, strictly typed, bounded connection codes. The complete code contains a password. Never log it. */
internal object LohsUserCodes {
    const val MAX_CODE = 4096
    const val JOIN_SCHEMA = "wanwei.lohs.join/1"
    const val CONFIRM_SCHEMA = "wanwei.lohs.confirm/1"
    class Join(val sessionId: String, val challenge: String, val expiresAtUtc: String,
        val ssid: String, val passphrase: String, val securityType: Int, val phonePin: String) {
        override fun toString() = "Join(redacted)"
    }
    class Confirmation(val sessionId: String, val challenge: String, val expiresAtUtc: String,
        val phonePin: String, val windowsPin: String, val localAddress: String,
        val remoteAddress: String, val prefixLength: Int) {
        override fun toString() = "Confirmation(redacted)"
    }
    class InvalidCode : IllegalArgumentException("INVALID_CONNECTION_CODE")
    private val joinKeys = setOf("schema", "sessionId", "challenge", "expiresAtUtc", "ssid", "passphrase", "securityType", "phonePin")
    private val confirmKeys = setOf("schema", "sessionId", "challenge", "phonePin", "windowsPin", "localAddress", "remoteAddress", "prefixLength", "expiresAtUtc")
    private fun reject(): Nothing = throw InvalidCode()
    private fun validSession(value: String) = runCatching {
        UUID.fromString(value).toString() == value && value != "00000000-0000-0000-0000-000000000000"
    }.getOrDefault(false)
    private fun validExpiry(value: String, now: Instant): Boolean = runCatching {
        val expiry = Instant.parse(value)
        expiry.toString() == value && !expiry.isBefore(now.minusSeconds(30)) && !expiry.isAfter(now.plusSeconds(300))
    }.getOrDefault(false)
    private fun string(fields: Map<String, Any>, key: String): String = fields[key] as? String ?: reject()
    private fun integer(fields: Map<String, Any>, key: String): Int = fields[key] as? Int ?: reject()
    private fun basic(session: String, challenge: String, pin: String, expiry: String, now: Instant) {
        if (!validSession(session) || !LocalHotspotFixturePolicy.noncePattern.matches(challenge) ||
            !LocalHotspotFixturePolicy.pinPattern.matches(pin) || !validExpiry(expiry, now)) reject()
    }
    fun encodeJoin(join: Join, now: Instant = Instant.now()): String {
        basic(join.sessionId, join.challenge, join.phonePin, join.expiresAtUtc, now)
        if (join.securityType !in 1..2 || !LocalHotspotSafety.usableCredentials(join.ssid, join.passphrase, join.securityType)) reject()
        return encode("WWJ1.", linkedMapOf("schema" to JOIN_SCHEMA, "sessionId" to join.sessionId,
            "challenge" to join.challenge, "expiresAtUtc" to join.expiresAtUtc, "ssid" to join.ssid,
            "passphrase" to join.passphrase, "securityType" to join.securityType, "phonePin" to join.phonePin))
    }
    fun parseJoin(code: String, now: Instant = Instant.now()): Join {
        val f = decode("WWJ1.", code)
        if (f.keys != joinKeys || string(f, "schema") != JOIN_SCHEMA) reject()
        val result = Join(string(f,"sessionId"), string(f,"challenge"), string(f,"expiresAtUtc"), string(f,"ssid"),
            string(f,"passphrase"), integer(f,"securityType"), string(f,"phonePin"))
        encodeJoin(result, now)
        return result
    }
    fun parseConfirmation(code: String, join: Join, now: Instant = Instant.now()): Confirmation {
        val f = decode("WWC1.", code)
        if (f.keys != confirmKeys || string(f,"schema") != CONFIRM_SCHEMA) reject()
        val result = Confirmation(string(f,"sessionId"), string(f,"challenge"), string(f,"expiresAtUtc"),
            string(f,"phonePin"), string(f,"windowsPin"), string(f,"localAddress"), string(f,"remoteAddress"), integer(f,"prefixLength"))
        basic(result.sessionId, result.challenge, result.phonePin, result.expiresAtUtc, now)
        if (result.sessionId != join.sessionId || result.challenge != join.challenge || result.phonePin != join.phonePin ||
            result.expiresAtUtc != join.expiresAtUtc || !LocalHotspotFixturePolicy.pinPattern.matches(result.windowsPin) ||
            !LocalHotspotFixturePolicy.validPeer(result.remoteAddress, result.prefixLength, result.localAddress)) reject()
        return result
    }
    private fun encode(prefix: String, fields: Map<String, Any>): String {
        val raw = fields.entries.joinToString(",", "{", "}") { (k,v) -> "${quote(k)}:${if(v is Int) v else quote(v as String)}" }
        return (prefix + Base64.getUrlEncoder().withoutPadding().encodeToString(raw.toByteArray(Charsets.UTF_8)))
            .also { if (it.length > MAX_CODE) reject() }
    }
    private fun quote(value: String): String = buildString {
        append('"')
        value.forEach { c -> when(c) {
            '"' -> append("\\\""); '\\' -> append("\\\\"); '\n' -> append("\\n"); '\r' -> append("\\r"); '\t' -> append("\\t")
            else -> if (c.code < 32) append("\\u%04x".format(c.code)) else append(c)
        } }
        append('"')
    }
    private fun decode(prefix: String, code: String): Map<String, Any> {
        try {
            if (code.length > MAX_CODE || !code.startsWith(prefix)) reject()
            val body = code.substring(prefix.length)
            if (body.isEmpty() || !body.matches(Regex("[A-Za-z0-9_-]+"))) reject()
            val bytes = Base64.getUrlDecoder().decode(body)
            if (Base64.getUrlEncoder().withoutPadding().encodeToString(bytes) != body) reject()
            val raw = Charsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT)
                .onUnmappableCharacter(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(bytes)).toString()
            return FlatJson(raw).read()
        } catch (_: InvalidCode) { throw InvalidCode() } catch (_: Exception) { reject() }
    }
    /** No coercion, duplicate fields, arrays, objects, comments, NaN or trailing data. */
    private class FlatJson(private val raw: String) {
        private var at = 0
        private fun whitespace() { while(at < raw.length && raw[at] in " \r\n\t") at++ }
        private fun take(c: Char) { whitespace(); if (at >= raw.length || raw[at++] != c) reject() }
        private fun text(): String {
            take('"')
            val output = StringBuilder()
            while(at < raw.length) {
                val c = raw[at++]
                if (c == '"') {
                    val result = output.toString()
                    val encoded = result.toByteArray(Charsets.UTF_8)
                    if (String(encoded, Charsets.UTF_8) != result) reject()
                    return result
                }
                if (c.code < 32) reject()
                if (c != '\\') { output.append(c); continue }
                if(at >= raw.length) reject()
                output.append(when(val escaped = raw[at++]) {
                    '"', '\\', '/' -> escaped
                    'b' -> '\b'; 'f' -> '\u000c'; 'n' -> '\n'; 'r' -> '\r'; 't' -> '\t'
                    'u' -> { if(at + 4 > raw.length) reject(); val n = raw.substring(at,at+4).takeIf { it.matches(Regex("[0-9a-fA-F]{4}")) }?.toInt(16) ?: reject(); at += 4; n.toChar() }
                    else -> reject()
                })
            }
            reject()
        }
        fun read(): Map<String, Any> {
            take('{'); whitespace()
            val result = linkedMapOf<String, Any>()
            if(at < raw.length && raw[at] == '}') { at++; whitespace(); if(at != raw.length) reject(); return result }
            while(true) {
                val key = text(); if(result.containsKey(key) || result.size >= 9) reject()
                take(':'); whitespace()
                val value: Any = if(at < raw.length && raw[at] == '"') text() else {
                    val start = at
                    while(at < raw.length && raw[at] in '0'..'9') at++
                    val token = raw.substring(start,at)
                    if(!token.matches(Regex("0|[1-9][0-9]*"))) reject()
                    token.toIntOrNull() ?: reject()
                }
                result[key] = value; whitespace()
                if(at >= raw.length) reject()
                when(raw[at++]) { '}' -> break; ',' -> Unit; else -> reject() }
            }
            whitespace(); if(at != raw.length) reject()
            return result
        }
    }
}
