package dev.wanwei.androidlab

import java.io.*
import java.net.*
import java.security.MessageDigest
import java.util.concurrent.*
import java.util.concurrent.atomic.AtomicBoolean

/** One user-approved file per private hotspot. HTTP is protected only by the Wi-Fi link.
 * No cookies, paths, directory listing, CORS, remote scripts or access logs. */
internal class PocketServer(
    address: Inet4Address,
    private val pin: String,
    private val page: ByteArray,
    private val offer: Item?,
    private val inbox: File,
    private val active: (String) -> Boolean,
    private val confirm: (String, Long, String) -> Boolean,
    private val progress: (Long, Long) -> Unit,
    private val finished: (Item?, String) -> Unit
) : Closeable {
    class Item(val file: File, val name: String, val digest: PocketRules.Copy)
    private val closed = AtomicBoolean()
    private val used = AtomicBoolean()
    private val lock = Any()
    private var attempts = 0
    private var peer: String? = null
    private val clients = ConcurrentHashMap.newKeySet<Socket>()
    private val pool = ThreadPoolExecutor(0, 4, 15, TimeUnit.SECONDS, SynchronousQueue())
    private val listener = ServerSocket().apply { bind(InetSocketAddress(address, 0), 4) }
    val authority = requireNotNull(address.hostAddress) + ":" + listener.localPort
    val baseUrl = "http://$authority/"
    init {
        require(pin.matches(Regex("[0-9]{8}")))
        require(offer == null || offer.digest.bytes in 0..PocketRules.MAX_BYTES)
    }

    fun start() {
        Thread({
            try {
                while (!closed.get()) {
                    val socket = listener.accept()
                    clients.add(socket)
                    if (closed.get()) { clients.remove(socket); socket.close(); break }
                    try {
                        pool.execute {
                            try { socket.use { handle(it) } }
                            catch (_: Exception) { /* Invalid or interrupted client. Never log request headers. */ }
                            finally { clients.remove(socket) }
                        }
                    } catch (_: RejectedExecutionException) {
                        clients.remove(socket); socket.close()
                    }
                }
            } catch (_: IOException) {
                if (!closed.get() && used.compareAndSet(false, true)) finished(null, "连接中断，请重新开始")
            }
        }, "WanweiPocket").apply { isDaemon = true }.start()
    }

    private class Request(val line: String, val headers: Map<String, String>, val length: Long)
    private fun parse(input: InputStream): Request {
        var remaining = 12_288
        fun line(): String {
            val out = StringBuilder()
            while (--remaining > 0 && out.length < 4096) {
                val n = input.read()
                if (n == 13) { require(input.read() == 10); return out.toString() }
                require(n in 32..126)
                out.append(n.toChar())
            }
            error("LIMIT")
        }
        val first = line()
        val fields = mutableMapOf<String, String>()
        while (true) {
            val header = line()
            if (header.isEmpty()) break
            val key = header.substringBefore(':').lowercase()
            require(':' in header && key.matches(Regex("[a-z0-9_-]{1,80}")) && fields.size < 64)
            require(fields.put(key, header.substringAfter(':').trim()) == null)
        }
        require("transfer-encoding" !in fields && "expect" !in fields && "content-encoding" !in fields)
        val len = fields["content-length"] ?: "0"
        require(len.matches(Regex("[0-9]{1,16}")))
        return Request(first, fields, len.toLong())
    }

    private fun handle(socket: Socket) {
        val ip = socket.inetAddress.hostAddress ?: return
        if (closed.get() || !active(ip)) return
        socket.soTimeout = 7_000
        val input = BufferedInputStream(socket.getInputStream(), 65536)
        val output = BufferedOutputStream(socket.getOutputStream(), 65536)
        fun head(code: Int, length: Long, type: String, extra: String = "") {
            val status = when(code) {
                200 -> "OK"; 400 -> "Bad Request"; 403 -> "Forbidden"; 410 -> "Gone"
                413 -> "Payload Too Large"; 507 -> "Insufficient Storage"; 429 -> "Too Many Requests"; else -> "Error"
            }
            val h = "HTTP/1.1 $code $status\r\nContent-Length: $length\r\nContent-Type: $type\r\n" +
                "Connection: close\r\nCache-Control: no-store, private\r\nX-Content-Type-Options: nosniff\r\n" +
                "Referrer-Policy: same-origin\r\nX-Frame-Options: SAMEORIGIN\r\n" +
                "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; frame-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'self'\r\n" +
                extra + "\r\n"
            output.write(h.toByteArray(Charsets.UTF_8))
        }
        fun reply(code: Int, body: String) {
            val bytes = body.toByteArray()
            head(code, bytes.size.toLong(), "text/plain; charset=utf-8")
            output.write(bytes); output.flush()
        }
        val req = try { parse(input) } catch (_: Exception) { return reply(400, "BAD_REQUEST") }
        val h = req.headers
        if (h["host"] != authority || (h["origin"] != null && h["origin"] != "http://$authority") ||
            h["sec-fetch-site"] == "cross-site") return reply(403, "DENIED")
        if (used.get()) return reply(410, "USED")
        if (req.line == "GET / HTTP/1.1" && req.length == 0L) {
            head(200, page.size.toLong(), "text/html; charset=utf-8")
            output.write(page); output.flush(); return
        }
        val info = req.line == "POST /v1/info HTTP/1.1"
        val save = req.line == "POST /v1/save HTTP/1.1"
        val fetch = req.line == "POST /v1/fetch HTTP/1.1" || save
        val upload = req.line == "POST /v1/upload HTTP/1.1"
        if (!info && !fetch && !upload || !upload && !save && req.length != 0L) return reply(400, "BAD_REQUEST")
        if (req.length > PocketRules.MAX_BYTES) return reply(413, "SIZE")
        val supplied = if (save) {
            if (h["origin"] != "http://$authority" || h["content-type"]?.substringBefore(';') != "application/x-www-form-urlencoded" ||
                req.length != 13L || h.containsKey("x-wanwei-code")) return reply(400, "FORM")
            val data = ByteArray(13)
            DataInputStream(input).readFully(data)
            val field = String(data, Charsets.US_ASCII)
            if (!Regex("code=[0-9]{8}").matches(field)) return reply(400, "FORM")
            field.substring(5)
        } else h["x-wanwei-code"].orEmpty()
        val auth = synchronized(lock) {
            when {
                attempts >= 5 -> 429
                !MessageDigest.isEqual(pin.toByteArray(), supplied.toByteArray()) -> {
                    if (supplied.isNotBlank()) attempts++
                    if (attempts >= 5) 429 else 403
                }
                peer != null && peer != ip -> 403
                !info && peer == null -> 403
                else -> { peer = ip; 200 }
            }
        }
        if (auth != 200) return reply(auth, "DENIED")
        if (info) {
            val body = if (offer == null) "WW1|upload" else
                "WW1|fetch|" + PocketRules.nameHeader(offer.name) + "|" + offer.digest.bytes + "|" + offer.digest.sha256
            return reply(200, body)
        }
        if (fetch != (offer != null) || (upload && "content-length" !in h)) return reply(400, "DIRECTION")
        val name = offer?.name ?: try { PocketRules.fromHeader(h["x-wanwei-name"]) }
            catch (_: Exception) { return reply(400, "NAME") }
        val size = offer?.digest?.bytes ?: req.length
        if (!used.compareAndSet(false, true)) return reply(410, "USED")
        var outcome: Item? = null
        var ownPartial = false
        var state = "未完成，已结束本次口令"
        try {
            if (offer == null && !PocketRules.fits(size, inbox.parentFile!!.usableSpace)) {
                state = "手机临时空间不足，已停止收发。请预留文件大小和至少 64 MiB 空间"
                return reply(507, "SPACE")
            }
            if (!confirm(name, size, ip) || closed.get() || !active(ip)) {
                state = "未确认，本次口令已失效"
                return reply(403, "REFUSED")
            }
            socket.soTimeout = PocketRules.IDLE_MS.toInt()
            var last = System.nanoTime()
            val notify = { now: Long ->
                val at = System.nanoTime()
                if (at - last >= 180_000_000L || now == size) {
                    last = at
                    progress(now, size)
                }
            }
            val allowed = { !closed.get() && active(ip) }
            if (offer != null) {
                check(offer.file.length() == size)
                head(200, size, "application/octet-stream", "Content-Disposition: " + PocketRules.disposition(offer.name) + "\r\n")
                val hash = offer.file.inputStream().use { PocketRules.copy(it,output,size,proceed=allowed,progress=notify) }
                check(hash == offer.digest)
                outcome = offer
                state = "文件已发出，请在对方设备确认保存"
            } else {
                check(PocketRules.fits(size, inbox.parentFile!!.usableSpace) && inbox.createNewFile())
                ownPartial = true
                val received = FileOutputStream(inbox).use { PocketRules.copy(input,it,size,proceed=allowed,progress=notify) }
                check(allowed() && inbox.length() == size)
                outcome = Item(inbox, name, received)
                state = "文件已接收，请另存到手机"
                reply(200, "WW1|received|" + received.bytes + "|" + received.sha256)
            }
        } finally {
            if (outcome == null && ownPartial) inbox.delete()
            if (!closed.get()) finished(outcome, state)
        }
    }

    override fun close() {
        if (closed.getAndSet(true)) return
        runCatching { listener.close() }
        clients.forEach { runCatching { it.close() } }
        pool.shutdownNow()
    }
}
