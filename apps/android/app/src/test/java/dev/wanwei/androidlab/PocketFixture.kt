package dev.wanwei.androidlab

import java.io.File
import java.net.Inet4Address
import java.net.InetAddress

/** Runs the production server with a loopback-only test transport in a fresh process.
 * Only receives generated fixture bytes. This class is in src/test and never packaged. */
object PocketFixture {
    @JvmStatic fun main(args:Array<String>) {
        val root=File(args[0])
        val page=File(args[1]).readBytes()
        val code="08154821"
        val bytes=ByteArray(2*1024*1024+73){(it*73+19).toByte()}
        val digest=PocketRules.copy(bytes.inputStream(),java.io.ByteArrayOutputStream())
        val source=File(root,"source.bin").apply {writeBytes(bytes)}
        val servers=listOf("fetch","upload","reject","wrong","winfetch","winupload","interrupt","zero","cancel","bulk","collision").map { kind->
            val download=kind in listOf("fetch","winfetch","reject","wrong","cancel")
            val inbox=File(root,"$kind.part")
            if (kind=="collision") inbox.writeText("retain-existing-file")
            val offer=if(download) PocketServer.Item(source,"万维 测试-01.bin",digest) else null
            val server=PocketServer(InetAddress.getByName("127.0.0.1") as Inet4Address,code,page,offer,inbox,
                {ip->ip=="127.0.0.1"},{_,_,_->kind!="reject"},{_,_->},{item,_->
                    File(root,"$kind.result").writeText(item?.digest?.sha256?:"DENIED")
                })
            server.start()
            File(root,"$kind.port").writeText(server.authority.substringAfter(':'))
            server
        }
        File(root,"ready").writeText("yes")
        try { System.`in`.bufferedReader().readLine() } finally { servers.forEach { it.close() } }
    }
}
