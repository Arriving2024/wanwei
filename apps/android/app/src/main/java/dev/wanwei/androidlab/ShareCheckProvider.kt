package dev.wanwei.androidlab

import android.content.ContentProvider
import android.content.ContentValues
import android.database.MatrixCursor
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.provider.OpenableColumns
import java.io.FileNotFoundException

/** Non-exported and read-only. One generated sample only. No directory or user content access. */
class ShareCheckProvider:ContentProvider() {
    private class Active(val sample:NativeShareCheck,val expiry:Long)
    companion object {
        @Volatile private var current:Active?=null
        fun uri(id:String):Uri=Uri.Builder().scheme("content").authority(BuildConfig.APPLICATION_ID+".sharecheck")
            .appendPath(id).appendPath("Wanwei-"+id.take(8)+".txt").build()
        @Synchronized internal fun open(sample:NativeShareCheck) {
            current=Active(sample,SystemClock.elapsedRealtime()+NativeShareCheck.LIFETIME)
        }
        @Synchronized internal fun remove(id:String) {
            if(current?.sample?.id==id)current=null
        }
    }
    override fun onCreate()=true
    private fun get(input:Uri):NativeShareCheck {
        val a=current?:throw FileNotFoundException()
        if(SystemClock.elapsedRealtime()>=a.expiry || input!=uri(a.sample.id))throw FileNotFoundException()
        return a.sample
    }
    override fun getType(uri:Uri):String?=try{get(uri);"text/plain"}catch(_:FileNotFoundException){null}
    override fun query(uri:Uri,projection:Array<out String>?,selection:String?,selectionArgs:Array<out String>?,sortOrder:String?):MatrixCursor {
        val sample=get(uri)
        val cols=(projection?:arrayOf(OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE)).take(32)
        return MatrixCursor(cols.toTypedArray()).apply{
            addRow(cols.map { c -> when(c) {
                OpenableColumns.DISPLAY_NAME->sample.label
                OpenableColumns.SIZE->sample.bytes.size.toLong()
                "mime_type"->"text/plain"
                else->null
            } })
        }
    }
    override fun openFile(uri:Uri,mode:String):ParcelFileDescriptor {
        if(mode!="r")throw FileNotFoundException()
        val bytes=get(uri).bytes
        return openPipeHelper(uri,"text/plain",null,bytes){fd,_,_,_,content->
            runCatching { ParcelFileDescriptor.AutoCloseOutputStream(fd).use{it.write(content)} }
        }
    }
    override fun insert(uri:Uri,values:ContentValues?):Uri?=throw UnsupportedOperationException()
    override fun update(uri:Uri,values:ContentValues?,selection:String?,selectionArgs:Array<out String>?)=throw UnsupportedOperationException()
    override fun delete(uri:Uri,selection:String?,selectionArgs:Array<out String>?)=throw UnsupportedOperationException()
}
