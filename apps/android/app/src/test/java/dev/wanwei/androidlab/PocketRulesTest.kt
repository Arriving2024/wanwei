package dev.wanwei.androidlab

import java.io.ByteArrayOutputStream
import org.junit.Test
import org.junit.Assert.*

class PocketRulesTest {
    @Test fun avoidReservedDeviceNamesWithSpaces() {
        assertEquals("Wanwei-file.bin",PocketRules.fileName("Con .txt"))
        assertEquals("Wanwei-file.bin",PocketRules.fileName("LpT1 .png"))
        assertEquals("控制 01.txt",PocketRules.fileName("控制 01.txt"))
    }
    @Test fun bluetoothInteropVector() {
        val value=PocketHint.encode("Wanwei-Test",50257)
        assertEquals("0100c4516849220b8925",value.joinToString("") { "%02x".format(it.toInt() and 255) })
        assertEquals("6849",PocketHint.tag(value))
        assertEquals(10,value.size)
        assertFalse(value.contentEquals(PocketHint.encode("Wanwei-Test2",50257)))
    }
    private fun denied(action:()->Any?) { assertTrue(runCatching { action() }.isFailure) }
    @Test fun exactLength() {
        val bytes=ByteArray(920571){it.toByte()}
        val actual=ByteArrayOutputStream()
        val d=PocketRules.copy(bytes.inputStream(),actual,bytes.size.toLong())
        assertArrayEquals(bytes,actual.toByteArray())
        assertEquals(d.bytes,bytes.size.toLong())
        assertEquals("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            PocketRules.copy(byteArrayOf().inputStream(),ByteArrayOutputStream(),0).sha256)
    }
    @Test fun truncatedAndOversized() {
        denied{PocketRules.copy("x".byteInputStream(),ByteArrayOutputStream(),2)}
        denied{PocketRules.copy("12345".byteInputStream(),ByteArrayOutputStream(),max=3)}
        denied{PocketRules.copy("x".byteInputStream(),ByteArrayOutputStream(),PocketRules.MAX_BYTES+1)}
    }
    @Test fun cancelMidway() {
        var accepted=true
        val sink=ByteArrayOutputStream()
        denied{PocketRules.copy(ByteArray(100000).inputStream(),sink,proceed={ accepted },progress={accepted=false})}
        assertEquals(65536,sink.size())
    }
    @Test fun fileNames(){
        listOf("报告 1.pdf","video.mov","🥕.jpg","x+y.txt").forEach { n->
            assertEquals(n,PocketRules.fromHeader(PocketRules.nameHeader(n)))
        }
        listOf("../x","\\foo","a:b","x\u0000", "b\u202Eexe").forEach {
            val n=PocketRules.fileName(it)
            assertTrue(n.none { c-> c in "/\\:\u0000\u202e" })
        }
        listOf("..","COM1.txt","NUL","a".repeat(201)).forEach { assertEquals("Wanwei-file.bin",PocketRules.fileName(it)) }
        denied{PocketRules.fromHeader("**")}
        denied{PocketRules.fromHeader("_w")}
    }
    @Test fun credentials(){
        repeat(30) { assertTrue(PocketRules.pin().matches(Regex("[0-9]{8}"))) }
        assertEquals("WIFI:T:WPA;S:one\\;two\\,test;P:q1\\:2\\;3\\\\4;;",
            PocketRules.wifiPayload("one;two,test","q1:2;3\\4",1))
        assertTrue(PocketRules.wifiPayload("abc","12345678",3).startsWith("WIFI:T:SAE;"))
        denied{PocketRules.wifiPayload("abc","12345678",0)}
    }
    @Test fun noOffOriginChat() {
        assertEquals("https://inbox.example:443",InboxRules.origin("https://inbox.example:443/"))
        listOf("http://inbox.example","https://me@bad.example/","https://host/q","https://host/?key",
            "https://host/#id","https://host:0","https://host:99999","https://host:").forEach { raw->denied { InboxRules.origin(raw) } }
        denied{ InboxRules.token("longtoken\r\nbad") }
        listOf("..","a/b","a\\b","..%2f","x#","x?b","x\n").forEach { denied{InboxRules.messages(it)} }
        assertEquals("/v1/chats/%21phone%3Aexample/messages",InboxRules.messages("!phone:example"))
    }
}
