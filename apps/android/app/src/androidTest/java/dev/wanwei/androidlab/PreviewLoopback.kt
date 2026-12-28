package dev.wanwei.androidlab

import android.app.Activity
import android.app.AlertDialog
import android.app.Instrumentation
import android.content.ContentValues
import android.content.DialogInterface
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.provider.MediaStore
import android.provider.OpenableColumns
import java.io.File
import java.net.Inet4Address
import java.net.InetAddress
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference

/**
 * Separate test APK for an emulator. No command, test receiver or transport switch in the app.
 * Uses the installed preview's actual server and confirmation, result and save implementations.
 * Host code is the packaged Windows program with --guest-loopback-test. Synthetic bytes only.
 */
class PreviewLoopback : Instrumentation() {
    private var large=false
    private var huge=false
    override fun onCreate(arguments: Bundle?) {
        super.onCreate(arguments)
        huge=arguments?.getString("size")=="huge"
        large=huge || arguments?.getString("size")=="large"
        start()
    }
    override fun onStart() {
        try {
            check(Build.VERSION.SDK_INT >= 33 && Build.HARDWARE == "ranchu" &&
                Build.MODEL == "Android SDK built for x86_64") { "Only for the project emulator" }
            verifyShareSample()
            exercise()
            finish(Activity.RESULT_OK, Bundle().apply { putString("result","WANWEI_APK_LOOPBACK_OK") })
        } catch (e:Throwable) {
            finish(Activity.RESULT_CANCELED, Bundle().apply {
                putString("failure",e.toString().take(160)+" "+e.stackTrace.take(3).joinToString())
            })
        }
    }

    private fun verifyShareSample() {
        val sample=NativeShareCheck.new()
        val uri=ShareCheckProvider.uri(sample.id)
        val resolver=targetContext.contentResolver
        ShareCheckProvider.open(sample)
        try {
            check(resolver.getType(uri)=="text/plain")
            check(resolver.query(uri,arrayOf(OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE),null,null,null)?.use {
                it.moveToFirst() && it.getString(0)==sample.label && it.getLong(1)==sample.bytes.size.toLong()
            }==true)
            check(resolver.openInputStream(uri)?.use { sample.sameBytes(it.readBytes()) }==true)
            check(runCatching{resolver.openOutputStream(uri)?.close()}.isFailure)
            val other=ShareCheckProvider.uri(java.util.UUID.randomUUID().toString())
            check(runCatching{resolver.openInputStream(other)?.close()}.isFailure)
        } finally { ShareCheckProvider.remove(sample.id) }
        check(runCatching{resolver.openInputStream(uri)?.close()}.isFailure)
        sendStatus(2,Bundle().apply{putString("provider","SAMPLE_READ_ONLY_AND_REVOKED")})
    }
    private fun exercise() {
        val context=targetContext
        val root=File(context.cacheDir,"integration-"+UUID.randomUUID()).apply { check(mkdir()) }
        val screen=startActivitySync(Intent(context, HubActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) as HubActivity
        waitForIdleSync()
        val type=HubActivity::class.java
        fun field(key:String)=type.getDeclaredField(key).apply {isAccessible=true}
        val generation=field("generation").getInt(screen)
        val confirm=type.getDeclaredMethod("confirm",Int::class.javaPrimitiveType,String::class.java,
            Long::class.javaPrimitiveType,String::class.java,Boolean::class.javaPrimitiveType).apply{isAccessible=true}
        val done=CountDownLatch(2)
        val inbound=AtomicReference<PocketServer.Item?>()
        val outbound=AtomicReference<PocketServer.Item?>()
        val length=if(huge)4_294_967_369L else if(large)536_870_985L else 2_097_225L
        check(root.usableSpace>=length * 2 + 384L * 1024 * 1024)
        val out=File(root,"out.bin")
        val block=ByteArray(1024*1024){(it*73+19).toByte()}
        out.outputStream().use { sink ->
            repeat((length/block.size).toInt()){
                if(large) { block[0]=it.toByte();block[1]=(it ushr 8).toByte() }
                sink.write(block)
            }
            sink.write(block,0,(length%block.size).toInt())
        }
        fun hash(input:java.io.InputStream)=input.use{
            PocketRules.copy(it,object:java.io.OutputStream(){
                override fun write(b:Int) {}
                override fun write(b:ByteArray,off:Int,len:Int) {}
            })
        }
        val digest=hash(out.inputStream())
        check(digest.bytes==length)
        val source=PocketServer.Item(out,if(huge)"loopback-4GiB.bin" else if(large)"loopback-512MiB.bin" else "万维 测试-01.bin",digest)
        val page=context.assets.open("pocket.html").use{it.readBytes()}
        fun server(sending:Boolean):PocketServer {
            return PocketServer(InetAddress.getByName("127.0.0.1") as Inet4Address,"08154821",page,
                if(sending)source else null,File(root,if(sending)"unused" else "in.bin"),
                {peer->peer=="127.0.0.1"},
                {name,size,peer->name==source.name && size==digest.bytes && peer=="127.0.0.1" &&
                    confirm.invoke(screen,generation,name,size,peer,sending)==true},
                {_,_->},{item,_->(if(sending)outbound else inbound).set(item);done.countDown()})
        }
        val upload=server(false)
        val download=server(true)
        val end=SystemClock.elapsedRealtime()+(if(huge)960_000L else if(large)420_000L else 60_000L)
        fun waitFor(condition:()->Boolean) {
            while(!condition()){
                check(SystemClock.elapsedRealtime()<end) { "Timed out in emulator flow" }
                SystemClock.sleep(70)
            }
        }
        try {
            download.start()
            upload.start()
            sendStatus(1, Bundle().apply {
                putString("ports",download.authority.substringAfter(':')+","+upload.authority.substringAfter(':'))
            })
            for(title in listOf("确认发送","接收")) {
                var acted=false
                waitFor {
                    runOnMainSync {
                        val dialog=field("prompt").get(screen) as? AlertDialog
                        val button=dialog?.getButton(DialogInterface.BUTTON_POSITIVE)
                        if(dialog?.isShowing==true && button?.text?.toString()==title) acted=button.performClick()
                    }
                    acted
                }
            }
            check(done.await(if(huge)680L else if(large)300L else 10L,TimeUnit.SECONDS))
            check(outbound.get()?.digest==digest)
            check(out.delete())
            val item=requireNotNull(inbound.get())
            check(item.digest==digest && hash(item.file.inputStream())==digest)
            runOnMainSync {
                field("received").set(screen,item)
                type.getDeclaredMethod("result",PocketServer.Item::class.java,String::class.java).apply{
                    isAccessible=true; invoke(screen,item,"Emulator check")
                }
            }
            // The URI belongs to this test. No picker automation or permission grants.
            val resolver=context.contentResolver
            val uri=requireNotNull(resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI,ContentValues().apply{
                put(MediaStore.MediaColumns.DISPLAY_NAME,"Wanwei-test-"+UUID.randomUUID()+".bin")
                put(MediaStore.MediaColumns.MIME_TYPE,"application/octet-stream")
                put(MediaStore.MediaColumns.IS_PENDING,1)
            }))
            try {
                runOnMainSync {
                    type.getDeclaredMethod("save",android.net.Uri::class.java).apply { isAccessible=true;invoke(screen,uri) }
                }
                waitFor {
                    var ok=false
                    runOnMainSync{ok=field("saved").getBoolean(screen)}
                    ok
                }
                check(!item.file.exists())
                check(hash(requireNotNull(resolver.openInputStream(uri)))==digest)
            } finally { check(resolver.delete(uri,null,null)==1) }
        } finally {
            download.close();upload.close()
            runOnMainSync { screen.finish() }
            for(name in listOf("out.bin","in.bin","unused")) File(root,name).delete()
            root.delete()
        }
    }
}
