package dev.wanwei.androidlab

import java.io.File
import java.io.OutputStream
import java.net.Inet4Address
import java.net.InetAddress

/** Test-only process. Runs the app server on loopback in a fresh fixture directory. */
object BulkFixture {
    @JvmStatic fun main(args: Array<String>) {
        val dir=File(args[0])
        val source=File(dir,"sample.bin")
        val page=File(args[1]).readBytes()
        require(source.length() in listOf(4_294_967_369L, 33_554_505L))
        val size=source.length()
        val checksum=source.inputStream().use {input ->
            PocketRules.copy(input,object:OutputStream(){
                override fun write(b:Int) {}
                override fun write(b:ByteArray,off:Int,len:Int) {}
            },size)
        }
        val address=InetAddress.getByName("127.0.0.1") as Inet4Address
        val name=if(size>1_000_000_000)"loopback-4GiB.bin" else "万维 视频 01.bin"
        val peers=listOf("fetch","upload","native","refuse").map{ kind ->
            val offer=if(kind=="upload")null else PocketServer.Item(source,name,checksum)
            val host=PocketServer(address,"08154821",page,offer,File(dir,"$kind.part"),
                { it=="127.0.0.1" }, { n,b,_ -> kind!="refuse" && b==size && n==name },
                {_,_->}, { item,_ -> File(dir,"$kind.result").writeText(item?.digest?.sha256?:"DECLINED") })
            host.start()
            File(dir,"$kind.port").writeText(host.authority.substringAfter(':'))
            host
        }
        File(dir,"ready").writeText(checksum.sha256)
        try{readLine()}finally{peers.forEach{it.close()}}
    }
}
