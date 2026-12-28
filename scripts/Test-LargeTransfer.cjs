'use strict'
// JVM production server, packaged Windows client and browser download manager.
// Local, generated data only. Requires WANWEI_JAVA, WANWEI_JVM_CP and a compiled Windows EXE.
const fs=require('node:fs'),path=require('node:path'),os=require('node:os'),crypto=require('node:crypto')
const {spawn,execFile}=require('node:child_process')
const {promisify}=require('node:util')
const {setTimeout:delay}=require('node:timers/promises')
const {createHash}=crypto
const {webkit,chromium}=require('playwright')
const assert=require('node:assert/strict')
const run=promisify(execFile)
const work=process.env.WANWEI_BULK_DIR||os.tmpdir()
const exe=path.resolve(process.argv[2]||'apps/windows/bin/Release/net10.0-windows10.0.26100.0/Wanwei.Windows.exe')
const large=4294967369,small=33554505
const pin='08154821'
const testFile=path.resolve('apps/android/app/src/main/assets/pocket.html')
function free(p){let s=fs.statfsSync(p);return s.bavail*s.bsize}
async function until(fn,ms=10000){
  let to=Date.now()+ms
  while(Date.now()<to){if(fn())return;await delay(40)}
  throw Error('Fixture timeout')
}
async function checksum(file){
  const hash=createHash('sha256')
  for await (const chunk of fs.createReadStream(file,{highWaterMark:1048576}))hash.update(chunk)
  return hash.digest('hex')
}
async function fixture(size,action){
  if(free(work)<size*3+2*1024**3||free(os.tmpdir())<size+1024**3)throw Error('Insufficient temporary space')
  const temp=fs.mkdtempSync(path.join(work,'wanwei-bulk-'))
  const f=name=>path.join(temp,name)
  const read=name=>fs.readFileSync(f(name),'utf8').trim()
  let child,diag=''
  try {
    const src=f('sample.bin')
    const out=fs.openSync(src,'wx')
    try{
      // Sparse logical file with distinct data on both sides of 2 and 4 GiB.
      fs.ftruncateSync(out,size)
      let chunk=crypto.randomBytes(1024*1024)
      for(let where of [0,Math.floor(size/2)-1048576,size-1048576])fs.writeSync(out,chunk,0,chunk.length,where)
      for(let off=0;off<size;off+=16777216) fs.writeSync(out,Buffer.from(('Wanwei-'+String(off)).padEnd(18,' ')),0,18,off)
    }finally{fs.closeSync(out)}
    child=spawn(process.env.WANWEI_JAVA,['-Xmx112m','-cp',process.env.WANWEI_JVM_CP,
      'dev.wanwei.androidlab.BulkFixture',temp,testFile],{windowsHide:true,stdio:['pipe','pipe','pipe']})
    child.stderr.on('data',b=>diag+=b)
    const hash=await checksum(src)
    await until(()=>child.exitCode!==null || (fs.existsSync(f('ready'))&&read('ready').length===64),180000)
    assert.equal(child.exitCode,null,diag)
    assert.equal(read('ready'),hash)
    await action({f,read,hash,port:op=>Number(read(op+'.port'))})
  }finally{
    if(child && child.exitCode===null){
      child.stdin.end('\n')
      await until(()=>child.exitCode!==null,12000).catch(()=>child.kill())
    }
    // Only names generated above in the fresh test directory.
    for(const name of ['sample.bin','ready',...['fetch','upload','native','refuse'].flatMap(k=>['.port','.result','.part'].map(x=>k+x))]){
      try{fs.unlinkSync(f(name))}catch(e){if(e.code!=='ENOENT')throw e}
    }
    fs.rmdirSync(temp)
  }
}
async function browsers({f,read,hash,port},engine,size){
  const bulk=size===large
  const filename=bulk?'loopback-4GiB.bin':'万维 视频 01.bin'
  const sample=f(filename)
  const browser=engine==='Edge'?await chromium.launch({headless:true,channel:'msedge',args:['--no-proxy-server']}):await webkit.launch({headless:true})
  try{
    const p=await browser.newPage({acceptDownloads:true,viewport:{width:390,height:844}})
    p.setDefaultTimeout(bulk?480000:17000)
    const seen=[],faults=[]
    if(process.env.WANWEI_TRACE_BROWSER==='1'){
      p.on('response',r=>console.log(engine,r.status(),new URL(r.url()).pathname,r.request().headers().origin))
      p.on('console',m=>console.log(engine,m.text().slice(0,160)))
      p.on('requestfailed',r=>console.log(engine,r.failure()?.errorText))
    }
    p.on('request',r=>seen.push(r.url()))
    p.on('pageerror',e=>faults.push(e.message))
    const url=op=>'http://127.0.0.1:'+port(op)+'/'
    const form=async(op,body='code='+pin,origin=url(op).slice(0,-1))=>fetch(url(op)+'v1/save',{
        method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded',Origin:origin},body})
    assert.equal((await form('native')).status,403)
    assert.equal((await form('native','code=00000000','https://other.invalid')).status,403)
    assert.equal((await form('native','wrong=123')).status,400)
    async function pair(op){
      await p.goto(url(op))
      await p.locator('#code').fill(pin)
      await p.locator('#join').click()
      await p.getByRole('button',{name:'用浏览器下载'}).waitFor()
    }
    await pair('native')
    const promise=p.waitForEvent('download')
    await p.locator('#go').click()
    const d=await promise
    assert.equal(await d.failure(),null)
    assert.equal(await checksum(await d.path()),hash)
    assert.equal(fs.statSync(await d.path()).size,size)
    assert.equal(d.suggestedFilename(),filename)
    await d.delete()
    await until(()=>fs.existsSync(f('native.result')))
    assert.equal(read('native.result'),hash)
    assert.equal((await form('native')).status,410)
    assert.ok(await p.locator('#save').isHidden())
    await pair('refuse')
    await p.locator('#go').click()
    await until(()=>fs.existsSync(f('refuse.result')),5000)
    assert.equal(read('refuse.result'),'DECLINED')
    console.log('PASS',engine,'native disk download',size,'bytes, filename, SHA-256, origin checks, denial, replay refusal')
    // Use an actual path so browser memory does not contain a four-GiB automation payload.
    fs.linkSync(f('sample.bin'),sample)
    try {
      await p.goto(url('upload'))
      await p.locator('#code').fill(pin)
      await p.locator('#join').click()
      await p.locator('#file').waitFor()
      await p.locator('#file').setInputFiles(sample)
      await p.locator('#go').click()
      await p.waitForFunction(()=>document.querySelector('#status').textContent.includes('手机已收到') || document.querySelector('#status').classList.contains('err'))
      assert.match(await p.locator('#status').innerText(),/手机已收到/)
      assert.ok((await p.locator('#sum').innerText()).includes(hash))
      await until(()=>fs.existsSync(f('upload.result')))
      assert.equal(read('upload.result'),hash)
      assert.equal(fs.statSync(f('upload.part')).size,size)
      assert.equal(await checksum(f('upload.part')),hash)
      console.log('PASS',engine,'browser upload',size,'bytes, SHA-256 receipt and disk read-back')
    }finally{fs.unlinkSync(sample)}
    assert.ok(seen.every(u=>u.startsWith('http://127.0.0.1:')&&!u.includes(pin)))
    assert.deepEqual(faults,[])
  }finally{await browser.close()}
}
async function main(){
  if(!process.argv.includes('--only-bulk')){
    const size=process.argv.includes('--browser-bulk')?large:small
    for (const b of ['Edge','WebKit'])await fixture(size,o=>browsers(o,b,size))
  }
  if(process.argv.includes('--bulk')||process.argv.includes('--only-bulk')){
    console.log('Running 4 GiB + 73 B round trip via loopback')
    await fixture(large,async({f,read,hash,port})=>{
      const temp=work
      const {stdout}=await run(exe,['--guest-large-check',port('fetch')+'',port('upload')+''],
         {windowsHide:true,timeout:900000,env:{...process.env,TMP:temp,TEMP:temp}})
      assert.ok(stdout.includes('PASS Kotlin to Windows')&&stdout.includes('PASS Windows to Kotlin'))
      await until(()=>fs.existsSync(f('upload.result')))
      assert.equal(read('fetch.result'),hash)
      assert.equal(read('upload.result'),hash)
      assert.equal(fs.statSync(f('upload.part')).size,large)
      assert.equal(await checksum(f('upload.part')),hash)
      console.log(stdout.trim())
      console.log('PASS original, both receipts, Windows disk read-back and final Kotlin disk hash all agree')
    })
  }
}
main().catch(e=>{console.error(e);process.exitCode=1})
