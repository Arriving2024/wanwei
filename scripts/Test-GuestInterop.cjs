'use strict'
// Exercise the exact Kotlin server used by the APK. Test sources are never included in the APK.
// Run from the repository root after building :app:compilePreviewUnitTestKotlin and the Windows app.
const assert = require('node:assert/strict')
const fs = require('node:fs')
const path = require('node:path')
const http = require('node:http')
const net = require('node:net')
const crypto = require('node:crypto')
const {spawn, execFile} = require('node:child_process')
const {promisify} = require('node:util')
const {setTimeout: delay} = require('node:timers/promises')
const {chromium, webkit} = require('playwright')
const run = promisify(execFile)
const parent = path.resolve('artifacts', 'interop')
fs.mkdirSync(parent,{recursive:true})
const base = fs.mkdtempSync(path.join(parent,'guest-'))
const pin='08154821'
const pageAsset=path.resolve('apps/android/app/src/main/assets/pocket.html')
const digest=buf=>crypto.createHash('sha256').update(buf).digest('hex')
const read=p=>fs.readFileSync(p,'utf8').trim()
async function until(fn,ms=10000) {
  let n=Date.now()+ms
  while(Date.now()<n){if(fn())return;await delay(50)}
  throw new Error('Timed out waiting for test peer')
}
function request(port,options={}) {
  return new Promise((resolve,reject)=>{
    const req=http.request({host:'127.0.0.1',port,path:options.path||'/v1/info',method:'POST',
      headers:{'X-Wanwei-Code':pin,...options.headers},agent:false,timeout:6000},reply=>{
        const chunks=[]
        reply.on('data',part=>chunks.push(part))
        reply.on('end',()=>resolve({status:reply.statusCode,data:Buffer.concat(chunks).toString()}))
      })
    req.on('timeout',()=>req.destroy(Error('timeout')))
    req.on('error',reject)
    req.end(options.bytes||Buffer.alloc(0))
  })
}
async function exercise(name){
  const dir=path.join(base,name)
  fs.mkdirSync(dir)
  const child=spawn(process.env.WANWEI_JAVA,['-cp',process.env.WANWEI_JVM_CP,'dev.wanwei.androidlab.PocketFixture',dir,pageAsset],
    {stdio:['pipe','pipe','pipe'],windowsHide:true})
  let diagnostics=''
  child.stdout.on('data',data=>{diagnostics+=data})
  child.stderr.on('data',data=>{diagnostics+=data})
  let browser
  try {
    await until(()=>child.exitCode!==null||fs.existsSync(path.join(dir,'ready')),18000)
    assert.equal(child.exitCode,null,diagnostics)
    const port=op=>+read(path.join(dir,op+'.port'))
    const url=op=>'http://127.0.0.1:'+port(op)+'/'
    const data=fs.readFileSync(path.join(dir,'source.bin'))
    const expected=digest(data)
    if(name==='Edge'){
      const {stdout}=await run(process.env.WANWEI_DOTNET,[process.env.WANWEI_APP,'--guest-loopback-test',String(port('winfetch')),String(port('winupload'))],{timeout:48000,windowsHide:true})
      assert.match(stdout,/PASS Android JVM/)
      assert.deepEqual(fs.readFileSync(path.join(dir,'winupload.part')),data)
      console.log(stdout.trim())
      assert.equal((await request(port('wrong'),{headers:{Origin:'https://example.invalid'}})).status,403)
      assert.equal((await request(port('wrong'),{headers:{Host:'untrusted.invalid'}})).status,403)
      assert.equal((await request(port('wrong'),{path:'/v1/fetch'})).status,403)
      for(let n=0;n<5;n++) assert.equal((await request(port('wrong'),{headers:{'X-Wanwei-Code':'00000000'}})).status,n===4?429:403)
      assert.equal((await request(port('wrong'))).status,429)
      assert.equal((await request(port('zero'))).data,'WW1|upload')
      assert.equal((await request(port('zero'),{path:'/v1/upload',headers:{'X-Wanwei-Name':'emVybw'}})).data,'WW1|received|0|'+digest(Buffer.alloc(0)))
      assert.equal(fs.statSync(path.join(dir,'zero.part')).size,0)
      assert.equal((await request(port('interrupt'))).data,'WW1|upload')
      const reduced=net.createConnection(port('interrupt'),'127.0.0.1')
      await new Promise((ok,bad)=>{
        reduced.on('connect',()=>reduced.end('POST /v1/upload HTTP/1.1\r\nHost: 127.0.0.1:'+port('interrupt')+'\r\nX-Wanwei-Code: '+pin+'\r\nX-Wanwei-Name: dGVzdC50eHQ\r\nContent-Length: 2000\r\n\r\nshort'))
        reduced.on('error',bad);reduced.on('close',ok);reduced.resume()
      })
      await until(()=>fs.existsSync(path.join(dir,'interrupt.result')))
      assert.ok(!fs.existsSync(path.join(dir,'interrupt.part')))
      assert.equal(read(path.join(dir,'interrupt.result')),'DENIED')
      assert.equal((await request(port('collision'))).data,'WW1|upload')
      await request(port('collision'),{path:'/v1/upload',headers:{'X-Wanwei-Name':'ZmlsZQ'}}).catch(()=>{})
      await until(()=>fs.existsSync(path.join(dir,'collision.result')))
      assert.equal(read(path.join(dir,'collision.result')),'DENIED')
      assert.equal(read(path.join(dir,'collision.part')),'retain-existing-file')
      console.log('PASS wrong Host and Origin, no pre-pair fetch, code lockout, zero bytes, collision and truncated upload cleanup')
      const cap=256*1024*1024
      assert.equal((await request(port('bulk'))).data,'WW1|upload')
      assert.equal((await request(port('bulk'),{path:'/v1/upload',headers:{'Content-Length':String(2**53),'X-Wanwei-Name':'YnVsaw'}})).status,413)
      if (process.env.WANWEI_LARGE_TEST==='1'){
        const chunk=Buffer.alloc(1024*1024,0x73)
        const hash=crypto.createHash('sha256')
        const receipt=await new Promise((resolve,reject)=>{
          const req=http.request({host:'127.0.0.1',port:port('bulk'),path:'/v1/upload',method:'POST',agent:false,
            headers:{'Content-Length':String(cap),'X-Wanwei-Code':pin,'X-Wanwei-Name':'YnVsaw'},timeout:30000},res=>{
              let result=''
              res.on('data',part=>{result+=part})
              res.on('end',()=>resolve(result))
              res.on('error',reject)
            })
          req.on('timeout',()=>req.destroy(Error('timeout')))
          req.on('error',reject)
          let n=0
          function more(){
            while(n<cap){
              hash.update(chunk)
              n+=chunk.length
              if(!req.write(chunk)){req.once('drain',more);return}
            }
            req.end()
          }
          more()
        })
        const expectedBulk=hash.digest('hex')
        assert.equal(receipt,'WW1|received|'+cap+'|'+expectedBulk)
        const saved=path.join(dir,'bulk.part')
        const fromDisk=crypto.createHash('sha256')
        for await(const bytes of fs.createReadStream(saved))fromDisk.update(bytes)
        assert.equal(fromDisk.digest('hex'),expectedBulk)
        fs.unlinkSync(saved)
        console.log('PASS 256 MiB streamed to production Kotlin server, disk SHA-256 and receipt match, out-of-range length rejected')
      }
    }
    browser=name==='WebKit'?await webkit.launch({headless:true}):await chromium.launch({channel:'msedge',headless:true,args:['--no-proxy-server']})
    const context=await browser.newContext({acceptDownloads:true,viewport:{width:390,height:844},locale:'zh-CN'})
    const page=await context.newPage()
    const unexpected=[]
    page.on('pageerror',err=>unexpected.push(err.message))
    page.setDefaultTimeout(15000)
    await page.route('**/*',async route=>{
      const u=new URL(route.request().url())
      if(u.hostname!=='127.0.0.1'&&u.protocol!=='blob:'){unexpected.push(u.hostname);return route.abort()}
      await route.continue()
    })
    async function pair(op){
      await page.goto(url(op),{waitUntil:'domcontentloaded'})
      if(op==='fetch'){
        assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth))
        await page.screenshot({path:path.join(base,name+'-join.png'),fullPage:true})
        await page.locator('#code').fill('00000000')
        await page.locator('#join').click()
        await page.waitForFunction(()=>document.querySelector('#status').textContent.includes('有误'))
      }
      await page.locator('#code').fill(pin)
      await page.locator('#join').click()
      await page.locator('#go').waitFor({state:'visible'})
    }
    await pair('fetch')
    assert.match(await page.locator('#detail').innerText(),/万维 测试-01.bin/)
    await page.locator('#go').click()
    await page.locator('#save').waitFor({state:'visible'})
    const download=page.waitForEvent('download')
    await page.locator('#save').click()
    const item=await download
    assert.equal(item.suggestedFilename(),'万维 测试-01.bin')
    const saved=path.join(dir,'browser-received.bin')
    await item.saveAs(saved)
    assert.deepEqual(fs.readFileSync(saved),data)
    assert.equal((await request(port('fetch'))).status,410)
    await pair('upload')
    await page.locator('#file').setInputFiles({name:'万维 测试-01.bin',mimeType:'application/octet-stream',buffer:data})
    await page.locator('#go').click()
    await page.waitForFunction(()=>document.querySelector('#status').textContent.includes('手机已收到'))
    assert.deepEqual(fs.readFileSync(path.join(dir,'upload.part')),data)
    assert.match(await page.locator('#sum').innerText(),new RegExp(expected))
    assert.equal((await request(port('upload'))).status,410)
    await page.screenshot({path:path.join(base,name+'-success.png'),fullPage:true})
    await pair('reject')
    await page.locator('#go').click()
    await page.waitForFunction(()=>document.querySelector('#status').textContent.includes('未同意'))
    assert.equal(await page.locator('#save').isVisible(),false)
    assert.equal((await request(port('reject'))).status,410)
    assert.deepEqual(unexpected,[])
    console.log('PASS '+name+' Android JVM upload/download '+data.length+' bytes each, matching SHA-256, wrong-code recovery, user denial, replay, no remote requests')
  }catch(err){
    console.error('FAIL '+name,diagnostics.slice(0,600))
    if(browser){
      const pg=browser.contexts()[0]?.pages()[0]
      if(pg)console.error((await pg.locator('#status').textContent({timeout:1000}).catch(()=>''))||'')
    }
    throw err
  }finally{
    if(browser)await browser.close()
    child.stdin.end('\n')
    await until(()=>child.exitCode!==null,4000).catch(()=>child.kill())
  }
}
;(async()=>{
  console.log('Evidence '+base)
  for(const name of ['Edge','WebKit'])await exercise(name)
})().catch(e=>{console.error(e.message.slice(0,800));process.exitCode=1})
