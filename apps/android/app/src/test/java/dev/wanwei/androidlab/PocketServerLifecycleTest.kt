package dev.wanwei.androidlab

import java.io.File
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketException
import java.nio.file.Files
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import org.junit.Assert.*
import org.junit.Test

/** Loopback only. A stalled visitor must not block another request or a user's stop. */
class PocketServerLifecycleTest {
    private val local = InetAddress.getByName("127.0.0.1") as Inet4Address
    private val code = "04129173"

    private fun exercise(
        onAdmit: () -> Unit = {},
        onConfirm: () -> Boolean = { error("Unexpected confirmation") },
        run: (PocketServer, File, AtomicInteger) -> Unit
    ) {
        val directory = Files.createTempDirectory("wanwei-stop").toFile()
        val inbox = File(directory, "in.part")
        val completions = AtomicInteger(0)
        try {
            PocketServer(local, code, "local".toByteArray(), null, inbox,
                { ip -> onAdmit(); ip == "127.0.0.1" }, { _, _, _ -> onConfirm() },
                { _, _ -> }, { _, _ -> completions.incrementAndGet() }
            ).use { server ->
                server.start()
                run(server, inbox, completions)
            }
        } finally {
            inbox.delete()
            directory.delete()
        }
    }

    private fun client(server: PocketServer) = Socket().apply {
        soTimeout = 3000
        connect(InetSocketAddress(local, server.authority.substringAfter(':').toInt()), 2000)
    }

    private fun Socket.writeText(s: String) {
        getOutputStream().write(s.toByteArray(Charsets.US_ASCII))
        getOutputStream().flush()
    }

    private fun info(server: PocketServer) {
        client(server).use { socket ->
            socket.writeText("POST /v1/info HTTP/1.1\r\nHost: " + server.authority + "\r\n" +
                "X-Wanwei-Code: $code\r\nContent-Length: 0\r\n\r\n")
            val response = socket.getInputStream().bufferedReader().readText()
            assertTrue(response.startsWith("HTTP/1.1 200 "))
            assertTrue(response.endsWith("WW1|upload"))
        }
    }

    private fun checkDisconnected(socket: Socket) {
        try {
            assertEquals(-1, socket.getInputStream().read())
        } catch (_: SocketException) {
            // An interrupted socket yields reset or EOF. A timeout must fail this test.
        }
    }

    @Test(timeout = 12000) fun partialHeadersDoNotBlockAnotherRequestOrStopping() {
        val first = CountDownLatch(1)
        exercise(onAdmit = { first.countDown() }) { server, inbox, done ->
            client(server).use { waiting ->
                waiting.writeText("GET / HTTP/1.1\r\nHost: ")
                assertTrue(first.await(3, TimeUnit.SECONDS))
                info(server)
                server.close()
                server.close()
                checkDisconnected(waiting)
                assertEquals(0, done.get())
                assertFalse(inbox.exists())
            }
        }
    }

    @Test(timeout = 12000) fun stoppingDuringConsentDoesNotWriteOrReportSuccess() {
        val waiting = CountDownLatch(1)
        val interrupted = CountDownLatch(1)
        val release = CountDownLatch(1)
        exercise(onConfirm = {
            waiting.countDown()
            try {
                release.await(8, TimeUnit.SECONDS)
                false
            } catch (_: InterruptedException) {
                interrupted.countDown()
                false
            }
        }) { server, inbox, done ->
            try {
                info(server)
                client(server).use { peer ->
                    val filename = PocketRules.nameHeader("test.txt")
                    peer.writeText("POST /v1/upload HTTP/1.1\r\nHost: " + server.authority + "\r\n" +
                        "X-Wanwei-Code: $code\r\nX-Wanwei-Name: $filename\r\n" +
                        "Content-Length: 3\r\n\r\nabc")
                    assertTrue(waiting.await(3, TimeUnit.SECONDS))
                    assertFalse(inbox.exists())
                    server.close()
                    assertTrue(interrupted.await(3, TimeUnit.SECONDS))
                    checkDisconnected(peer)
                    assertEquals(0, done.get())
                    assertFalse(inbox.exists())
                }
            } finally { release.countDown() }
        }
    }

    @Test(timeout = 9000) fun stopClosesIdleListenerAndAllowsNewSession() {
        repeat(3) {
            exercise { server, inbox, done ->
                info(server)
                server.close()
                val refused = try {
                    client(server).use { false }
                } catch (_: java.net.ConnectException) { true }
                assertTrue(refused)
                assertFalse(inbox.exists())
                assertEquals(0, done.get())
            }
        }
        exercise { server, _, _ -> info(server) }
    }
}
