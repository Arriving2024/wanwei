'use strict'
// On the project x86_64 emulator only. This test replaces the app's radio setup with ADB loopback.
// Installs the preview and a separate instrumentation APK. Does not touch physical devices.
const assert=require('node:assert/strict')
const {execFileSync,spawn,execFile}=require('node:child_process')
const {promisify}=require('node:util')
const path=require('node:path')
const fs=require('node:fs')
const hash=data=>require('node:crypto').createHash('sha256').update(data).digest('hex')
const adb=path.resolve('.tools/android-sdk/platform-tools/adb.exe')
const app=path.resolve(process.argv[2]||'apps/windows/bin/Release/net10.0-windows10.0.26100.0/Wanwei.Windows.exe')
const apk=path.resolve(process.argv[3]||'apps/android/app/build/outputs/apk/preview/app-preview.apk')
const test=path.resolve('apps/android/app/build/outputs/apk/androidTest/preview/app-preview-androidTest.apk')
const serial=process.env.WANWEI_TEST_AVD||'emulator-5584'
const huge=process.env.WANWEI_APK_BULK==='4G'
const large=huge||process.env.WANWEI_APK_BULK==='1'
const opts={windowsHide:true,encoding:'utf8',timeout:30000}
const run=(...args)=>execFileSync(adb,['-s',serial,...args],opts).trim()
async function checkUI(){
  assert.match(serial,/^emulator-[0-9]+$/)
  assert.equal(run('emu','avd','name').split(/\s/)[0],'wanwei_api36')
  assert.equal(run('shell','getprop','ro.boot.qemu'),'1')
  assert.ok(fs.existsSync(app)&&fs.existsSync(apk)&&fs.existsSync(test))
  const bytes=fs.readFileSync(apk)
  console.log('Testing app SHA-256',hash(bytes))
  assert.match(run('install','-r',apk),/Success/)
  assert.doesNotMatch(run('shell','dumpsys','package','dev.wanwei.androidlab'),/DEBUGGABLE|HotspotLabProvider/)
  assert.match(run('install','-r','-t',test),/Success/)
  const forwards=[]
  const child=spawn(adb,['-s',serial,'shell','am','instrument','-w','-r',
    ...(large?['-e','size',huge?'huge':'large']:[]),'dev.wanwei.androidlab.test/dev.wanwei.androidlab.PreviewLoopback'],{windowsHide:true,timeout:huge?1080000:large?480000:80000})
  let log=''
  const closed=new Promise(ok=>child.on('close',ok))
  try{
    const endpoints=await new Promise((ok,bad)=>{
      const read=buf=>{
        log+=buf.toString()
        const found=log.match(/ports=(\d+),(\d+)/)
        if(found)ok(found.slice(1,3))
      }
      child.on('error',bad)
      child.stdout.on('data',read)
      child.stderr.on('data',read)
      child.on('close',()=>bad(new Error('Instrumentation closed before ready: '+log.slice(-620))))
    })
    for(const p of endpoints){
      assert.ok(+p>=1024&&+p<=65535)
      run('forward','--no-rebind','tcp:'+p,'tcp:'+p)
      forwards.push(p)
    }
    const result=await promisify(execFile)(app,[huge?'--guest-large-check':large?'--guest-emulator-check':'--guest-loopback-test',...endpoints],{...opts,timeout:huge?840000:large?400000:46000})
    if(huge){assert.match(result.stdout,/PASS Kotlin to Windows, 4294967369/);assert.match(result.stdout,/PASS Windows to Kotlin, 4294967369/);console.log(result.stdout.trim())}
    else if(large){assert.match(result.stdout,/PASS Kotlin to Windows, 536870985/);assert.match(result.stdout,/PASS Windows to Kotlin, 536870985/);console.log(result.stdout.trim())}
    else assert.match(result.stdout,/PASS Android JVM/)
    await closed
    assert.match(log,/WANWEI_APK_LOOPBACK_OK/)
    assert.match(log,/SAMPLE_READ_ONLY_AND_REVOKED/)
    console.log('PASS share sample provider name and byte count, byte comparison, write refusal, unrelated URI and revocation.')
    console.log('PASS installed APK and packaged Windows over ADB loopback, '+(huge?4294967369:large?536870985:2097225)+' bytes each direction, both consent dialogs, app save, disk comparison and cache cleanup.')
  }catch(err){
    console.error(log.slice(-950))
    throw err
  }finally{
    if(child.exitCode===null){child.kill();run('shell','am','force-stop','dev.wanwei.androidlab')}
    for(const p of forwards)run('forward','--remove','tcp:'+p)
    assert.match(run('uninstall','dev.wanwei.androidlab.test'),/Success/)
    console.log('Removed test-only APK and local forwarding rules.')
  }
}
checkUI().catch(err=>{console.error(err.message.slice(0,800));process.exitCode=1})
