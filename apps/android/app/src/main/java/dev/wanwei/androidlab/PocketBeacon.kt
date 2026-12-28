package dev.wanwei.androidlab

import android.annotation.SuppressLint
import android.bluetooth.BluetoothManager
import android.bluetooth.le.*
import android.content.Context
import android.os.ParcelUuid

/** Opt-in, one-way BLE hint. Does not transmit the Wi-Fi password, PIN, identity or payload. */
internal class PocketBeacon(context: Context,private val state: (String)->Unit) {
    private val manager=context.applicationContext.getSystemService(BluetoothManager::class.java)
    private var advertiser:BluetoothLeAdvertiser?=null
    private var closed=false
    private var tag=""
    private val callback=object:AdvertiseCallback(){
        override fun onStartSuccess(effective: AdvertiseSettings) {
            if(closed) stop() else state("电脑可发现   ·   核对标记  $tag")
        }
        override fun onStartFailure(errorCode:Int) {
            if (!closed) state("蓝牙广播不可用，请扫码或手动填写")
        }
    }
    @SuppressLint("MissingPermission")
    fun start(ssid:String,port:Int){
        if (closed) return
        try {
            val radio=manager?.adapter?.bluetoothLeAdvertiser
            if(radio==null){state("未开启蓝牙，可扫码或手动填写");return}
            val bytes=PocketHint.encode(ssid,port)
            tag=PocketHint.tag(bytes)
            val data=AdvertiseData.Builder()
                .setIncludeDeviceName(false).setIncludeTxPowerLevel(false)
                .addServiceData(ParcelUuid.fromString(PocketHint.SERVICE),bytes).build()
            val settings=AdvertiseSettings.Builder().setConnectable(false)
                .setAdvertiseMode(AdvertiseSettings.ADVERTISE_MODE_BALANCED)
                .setTxPowerLevel(AdvertiseSettings.ADVERTISE_TX_POWER_LOW)
                .build()
            advertiser=radio
            radio.startAdvertising(settings,data,callback)
        }catch (_:Exception){state("暂时无法广播，请扫码或手动填写")}
    }
    @SuppressLint("MissingPermission")
    fun stop() {
        closed=true
        runCatching {advertiser?.stopAdvertising(callback)}
    }
}
