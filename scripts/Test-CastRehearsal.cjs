'use strict'
// Drives Wanwei's hidden WPF rehearsal and the actual browser viewer. No desktop capture.
const {chromium, webkit}=require('playwright')
const path = require('node:path')
const {spawn}=require('node:child_process')
const assert=require('node:assert/strict')
const readline=require('node:readline')
const exe=path.resolve(process.argv[2]||'apps/windows/bin/Release/net10.0-windows10.0.26100.0/Wanwei.Windows.exe')
async function run(name){
  const browser=name==='Edge'?await chromium.launch({headless:true,channel:'msedge',args:['--no-proxy-server']}):await webkit.launch({headless:true})
  const host=spawn(exe,['--cast-ui-check'],{windowsHide:true,timeout:95000})
  const lines=readline.createInterface({input:host.stdout,crlfDelay:Infinity})[Symbol.asyncIterator]()
  let errors=''
  host.stderr.on('data',b=>errors+=b)
  const done=new Promise(resolve=>host.on('close',resolve))
  try{
    const page=await browser.newPage({viewport:{width:1024,height:768}})
    page.setDefaultTimeout(17500)
    const faults=[]
    page.on('pageerror',e=>faults.push(e.message))
    page.on('request',r=>{if(!/^(http:\/\/127\.0\.0\.1:|blob:)/.test(r.url()))faults.push('Nonlocal request')})
    for (const mode of ['JPEG','PNG']){
      const {value}=await lines.next()
      assert.ok(value && value.startsWith('LOCAL '+mode+' '),'Missing local rehearsal details')
      const [, ,url,pin]=value.split(' ')
      assert.match(url,/^http:\/\/127\.0\.0\.1:\d+\/$/)
      assert.ok(/^\d{8}$/.test(pin))
      const res=await page.goto(url)
      assert.ok(!(await res.text()).includes(pin))
      assert.equal(await page.locator('h1').innerText(),'在本机观看动态测试图')
      await page.locator('#pin').fill(pin.slice(0,4)+'  '+pin.slice(4))
      assert.equal(await page.locator('#pin').inputValue(),pin)
      await page.locator('#join').click()
      if(mode==='JPEG'){
        await page.waitForFunction(()=>Number(document.querySelector('#screen').dataset.frames)>17)
        assert.ok(await page.locator('#stage').isVisible())
        await page.locator('#stop').click()
      }else{
        await page.waitForFunction(()=>document.querySelector('#stage').hidden && document.querySelector('#status').textContent.includes('清除'))
      }
      assert.ok(await page.locator('#stage').isHidden())
      const stats=await page.locator('#screen').evaluate(c=>[c.width,c.height,Number(c.dataset.frames)])
      assert.ok(stats[0]===1 && stats[1]===1 && stats[2]>0)
      const released=await lines.next()
      assert.ok(released.value==='RELEASED','UI did not return to home after viewer stopped')
      await assert.rejects(fetch(url,{signal:AbortSignal.timeout(2500)}))
      console.log('PASS',name,mode,'WPF rehearsal, chart only,',stats[2],'frames, canvas cleared, viewer address closed')
    }
    assert.equal(await done,0)
    assert.deepEqual(faults,[])
    console.log('PASS',name,'third run cancelled while waiting, controls restored')
  }catch(e){if(errors)console.error(errors.slice(-400));throw e}
  finally{if(host.exitCode===null)host.kill(); await browser.close()}
}
;(async()=>{for(const name of ['Edge','WebKit'])await run(name)})().catch(e=>{console.error(e.message.slice(0,300));process.exitCode=1})
