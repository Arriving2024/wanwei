'use strict'
// No physical screen capture. Only the program's own synthetic frames on 127.0.0.1.
const path=require('node:path'), fs=require('node:fs'), assert=require('node:assert/strict')
const {spawn}=require('node:child_process'),{setTimeout:delay}=require('node:timers/promises')
const {webkit,chromium}=require('playwright')
const target=path.resolve(process.argv[2]||'apps/windows/bin/Release/net10.0-windows10.0.26100.0/Wanwei.Windows.exe')
const out=path.resolve('artifacts/cast')
fs.mkdirSync(out,{recursive:true})
async function run(name) {
 const browser=name==='Edge'?await chromium.launch({headless:true,channel:'msedge',args:['--no-proxy-server']}):await webkit.launch({headless:true})
 const child=spawn(target,['--cast-check'],{windowsHide:true,timeout:125000})
 let lines='',errors='',client=''
 child.stdout.on('data',d=>lines+=d);child.stderr.on('data',d=>errors+=d)
 const exited=new Promise(resolve=>child.on('close',resolve))
 try {
   for(let i=0;i<160&&!lines.includes('\n')&&child.exitCode===null;i++) await delay(100)
   assert.ok(lines.startsWith('CHART '),errors)
   const t=lines.split(/\r?\n/)[0].split(' ')
   const page=await browser.newPage({viewport:{width:390,height:844}})
   const faults=[]
   page.on('pageerror',e=>faults.push(e.message))
   page.on('request',r=>{if(!r.url().startsWith('http://127.0.0.1:')&&!r.url().startsWith('blob:'))faults.push('Unexpected request')})
   page.on('console',m=>{if(m.type()==='error')client+=m.text().slice(0,145)+'\n'})
   page.setDefaultTimeout(9000)
   async function open(i){
     assert.match(t[i],/^http:\/\/127\.0\.0\.1:\d+\/$/)
     const response=await page.goto(t[i])
     assert.ok(!(await response.text()).includes(t[i+1]))
     assert.equal((await fetch(t[i]+'screen')).status,403)
     assert.equal((await fetch(t[i]+'?probe')).status,403)
   }
   async function join(pin){
     await page.locator('#pin').fill(pin)
     await page.locator('#join').click()
   }
   await open(7)
   await page.screenshot({path:path.join(out,name+'-join.png')})
   const wrong=t[8]==='11111111'?'22222222':'11111111'
   for(let i=0;i<5;i++){
     await join(wrong)
     await page.waitForFunction(()=>!document.getElementById('join').disabled)
     assert.ok(await page.locator('#stage').isHidden())
     assert.match(await page.locator('#status').innerText(),i===4?/用完/:/不正确/)
   }
   await open(5)
   await join(t[6])
   await page.waitForFunction(()=>document.getElementById('status').innerText.includes('未同意'))
   assert.ok(await page.locator('#stage').isHidden())
   await page.setViewportSize({width:1130,height:778})
   for (const i of [1,3]){
     await open(i)
     const mode=i===1?'jpeg':'png', goal=i===1?82:28
     await page.evaluate(()=>{window.sampled=[];const draw=CanvasRenderingContext2D.prototype.drawImage
       CanvasRenderingContext2D.prototype.drawImage=function(...args){
        const ret=draw.call(this,...args)
        if(this.canvas.id==='screen')window.sampled.push(performance.now())
        return ret
       }})
     await join(t[i+1])
     await page.waitForFunction(()=>window.sampled.length>=4,null,{timeout:13500})
     await page.waitForFunction(()=>window.sampled.length>=10)
     const info=await page.locator('canvas').evaluate(c=>{
      const sample=(x,y)=>Array.from(c.getContext('2d').getImageData(x,y,1,1).data)
      return {a:sample(140,630),b:sample(320,625),width:c.width,height:c.height}
     })
     assert.deepEqual([info.width,info.height],[1280,720])
     for(const [index,v] of [130,237,210,255].entries())assert.ok(Math.abs(info.a[index]-v)<=(i===3?0:8),JSON.stringify(info))
     assert.notDeepEqual(info.a,info.b)
     const before=await page.locator('#screen').evaluate(c=>c.toDataURL())
     await page.waitForFunction(()=>window.sampled.length>=16)
     const changed=await page.locator('#screen').evaluate((c,b)=>c.toDataURL()!==b,before)
     assert.equal(changed,true)
     if(i===1) {
       const other=await browser.newPage()
       await other.goto(t[i])
       await other.locator('#pin').fill(t[i+1]);await other.locator('#join').click()
       await other.waitForFunction(()=>!document.getElementById('join').disabled,null,{timeout:4500})
       assert.ok(await other.locator('#stage').isHidden())
       await other.close()
     }
     await page.screenshot({path:path.join(out,name+'-'+mode+'.png')})
     await page.waitForFunction(n=>window.sampled.length>=n,goal,{timeout:25000})
     const times=await page.evaluate(()=>window.sampled)
     await page.locator('#stop').click()
     assert.ok(await page.locator('#stage').isHidden())
     assert.equal(await page.locator('canvas').evaluate(c=>c.width),1)
     const gaps=times.slice(1).map((x,j)=>x-times[j]).sort((a,b)=>a-b)
     const metrics={engine:name,mode,frames:times.length,fps:+(1000*(times.length-1)/(times.at(-1)-times[0])).toFixed(2),
       intervalMedianMs:+gaps[Math.floor(gaps.length/2)].toFixed(2),intervalP95Ms:+gaps[Math.floor(gaps.length*.95)].toFixed(2)}
     console.log('PASS moving test pattern, decoded pixels, browser frame intervals',JSON.stringify(metrics))
     fs.writeFileSync(path.join(out,name+'-'+mode+'.json'),JSON.stringify(metrics,null,2))
   }
   assert.deepEqual(faults,[])
   assert.equal(await exited,0,errors)
   console.log(lines.split(/\r?\n/).slice(1).join('\n').trim())
   console.log('PASS '+name+' code lockout, user denial, exclusive viewer, no query parameters, stop and canvas clear, loopback only')
 }catch(e){console.error(name,errors.slice(-320),client.slice(-460));throw e}
 finally {if(child.exitCode===null)child.kill();await browser.close()}
}
;(async()=>{for(const engine of ['Edge','WebKit'])await run(engine)})().catch(e=>{console.error(e.message.slice(0,460),e.stack.split('\n').slice(-3).join('\n'));process.exitCode=1})
