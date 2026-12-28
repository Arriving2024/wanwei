'use strict'
// Starts only the loopback-only sample host; does not advertise a Wi-Fi network.
const assert=require('node:assert/strict')
const {spawn}=require('node:child_process')
const {webkit,chromium}=require('playwright')
const path=require('node:path')
const fs=require('node:fs')
const crypto=require('node:crypto')
const {setTimeout:delay}=require('node:timers/promises')
const target=path.resolve(process.argv[2]||'apps/windows/bin/Release/net10.0-windows10.0.26100.0/Wanwei.Windows.exe')
const parent=path.resolve('artifacts','interop')
fs.mkdirSync(parent,{recursive:true})
const dir=fs.mkdtempSync(path.join(parent,'desktop-'))
const bytes=Buffer.alloc(2*1024*1024+73)
for(let i=0;i<bytes.length;i++)bytes[i]=i*73+19
const expected=crypto.createHash('sha256').update(bytes).digest('hex')
const name='万维 测试-01.bin'
async function run(engine){
  const browser=engine==='WebKit'?await webkit.launch({headless:true}):await chromium.launch({headless:true,channel:'msedge',args:['--no-proxy-server']})
  const sample=spawn(target,['--guest-browser-check'],{windowsHide:true,timeout:80000})
  let log='',errors=''
  sample.stdout.on('data',s=>{log+=s})
  sample.stderr.on('data',s=>{errors+=s})
  const finished=new Promise(ok=>sample.on('close',ok))
  try {
    const until=Date.now()+14000
    while(!log.includes('\n')&&sample.exitCode===null&&Date.now()<until)await delay(80)
    assert.ok(log.startsWith('TEST '),errors.slice(-310))
    const split=log.trim().split(' ')
    const context=await browser.newContext({acceptDownloads:true,viewport:{width:390,height:844},locale:'zh-CN'})
    const pg=await context.newPage()
    const unexpected=[]
    pg.on('pageerror',e=>unexpected.push(e.message))
    pg.setDefaultTimeout(10000)
    await pg.route('**/*',route=>{
      const u=new URL(route.request().url())
      if(u.hostname!=='127.0.0.1'&&u.protocol!=='blob:'){unexpected.push(u.hostname);return route.abort()}
      return route.continue()
    })
    async function pair(i){
      assert.match(split[i],/^http:\/\/127\.0\.0\.1:\d+\/$/)
      await pg.goto(split[i],{waitUntil:'domcontentloaded'})
      if(i===1){
        assert.ok(await pg.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
        await pg.locator('#code').fill(split[i+1]==='12345678'?'12345679':'12345678')
        await pg.locator('#join').click()
        await pg.waitForFunction(()=>document.querySelector('#status').textContent.includes('有误'))
      }
      await pg.locator('#code').fill(split[i+1])
      await pg.locator('#join').click()
      await pg.locator('#go').waitFor({state:'visible'})
      if(i!==7)assert.match(await pg.locator('#intro').innerText(),/电脑/)
    }
    await pair(1)
    await pg.locator('#go').click()
    await pg.locator('#save').waitFor({state:'visible'})
    const down=pg.waitForEvent('download')
    await pg.locator('#save').click()
    const item=await down
    assert.equal(item.suggestedFilename(),name)
    const file=path.join(dir,engine+'.bin')
    await item.saveAs(file)
    assert.deepEqual(fs.readFileSync(file),bytes)
    assert.equal((await fetch(split[1]+'v1/info',{method:'POST',headers:{'X-Wanwei-Code':split[2]}})).status,410)
    await pair(3)
    await pg.locator('#file').setInputFiles({name,mimeType:'application/octet-stream',buffer:bytes})
    await pg.locator('#go').click()
    await pg.waitForFunction(()=>document.querySelector('#status').textContent.includes('电脑已收到'))
    assert.ok((await pg.locator('#sum').innerText()).includes(expected))
    await pg.screenshot({path:path.join(dir,engine+'-ok.png'),fullPage:true})
    await pair(7)
    const native=pg.waitForEvent('download')
    await pg.locator('#go').click()
    const saved=await native
    assert.equal(saved.suggestedFilename(),'万维 视频 01.bin')
    assert.deepEqual(fs.readFileSync(await saved.path()),Buffer.concat(Array(5).fill(bytes)))
    console.log('PASS native browser download from Windows with Unicode via '+engine)
    await pair(5)
    await pg.locator('#go').click()
    await pg.waitForFunction(()=>document.querySelector('#status').textContent.includes('未同意'))
    assert.equal(await pg.locator('#save').isVisible(),false)
    assert.deepEqual(unexpected,[])
    assert.equal(await finished,0)
    assert.ok(log.includes('SYNTHETIC_BROWSER_OK'))
    console.log('PASS Windows host with '+engine+', 2097225 bytes in each direction, SHA-256, wrong code, replay, denial and no external requests.')
  }finally{
    await browser.close()
    if(sample.exitCode===null)sample.kill()
  }
}
;(async()=>{console.log(dir);for(const engine of ['Edge','WebKit'])await run(engine)})()
  .catch(e=>{console.error(e.message.slice(0,520));process.exitCode=1})
