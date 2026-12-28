// node scripts/Test-Site.cjs [public-directory] [optional-offline-directory]
const fs = require('node:fs')
const path = require('node:path')
const http = require('node:http')
const assert = require('node:assert/strict')
const {pathToFileURL, fileURLToPath} = require('node:url')
const {chromium,webkit} = require('playwright')
const root = path.resolve(process.argv[2] || 'site')
const local = process.argv[3] && path.resolve(process.argv[3])
const expected = ['index.html','mark.svg','valley.svg','style.css','site.js','media/home50.png','media/windows.png','media/windows-cast.png','media/android-0.5.0-qr.png'].sort()
const types = {'.html':'text/html; charset=utf-8','.css':'text/css; charset=utf-8','.js':'text/javascript; charset=utf-8','.svg':'image/svg+xml','.png':'image/png'}
const port = http.createServer((req,res) => {
  const name = req.url === '/wanwei/' ? 'index.html' : req.url.slice('/wanwei/'.length).split('?')[0]
  if (req.method !== 'GET' || !req.url.startsWith('/wanwei/') || !expected.includes(name)) {
    res.writeHead(404); res.end(); return
  }
  res.writeHead(200,{'Content-Type':types[path.extname(name)],'Cache-Control':'no-store'})
  res.end(fs.readFileSync(path.join(root,name)))
})
const errors=[]
async function testOne(b,engine,url,channel,allow) {
  const page = await b.newPage({viewport:{width:1440,height:910},reducedMotion:'reduce'})
  page.setDefaultTimeout(6500)
  const remote = new Set()
  page.on('pageerror',err=>errors.push(err.message))
  page.on('console',msg=>{if(msg.type()==='error')errors.push(msg.text().slice(0,150))})
  page.on('response',res=>{if(res.status()>=400)errors.push(String(res.status())+' '+res.url())})
  await page.route(/^https?:/,route=>{
    if (allow && route.request().url().startsWith(allow)) return route.continue()
    remote.add(route.request().url())
    return route.abort()
  })
  await page.goto(url)
  await page.evaluate(async()=>{
    await document.fonts.ready
    await Promise.all([...document.images].map(img=>img.decode()))
  })
  assert.equal(await page.locator('main h1').count(),1)
  assert.equal(await page.locator('[data-channel]').getAttribute('data-channel'),channel)
  const links=await page.evaluate(()=>[...document.links].map(a=>[a.href,a.textContent.trim()]))
  for (const [u,label] of links) {
    assert.ok(label.length)
    const address=new URL(u)
    if (address.hash && u.split('#')[0]===url) {
      assert.equal(await page.locator(address.hash).count(),1,u)
    } else if (u.startsWith('file:') && channel==='local') {
      const actual=path.resolve(fileURLToPath(u))
      assert.ok(actual.startsWith(path.dirname(local)+path.sep) && fs.statSync(actual).isFile(),u)
    } else assert.ok(u.startsWith('https://github.com/Arriving2024/wanwei'),u)
  }
  assert.ok(links.some(([url])=>url.endsWith('/releases/tag/p0-0.3.1')))
  if(channel==='local') {
    assert.ok(links.some(([url])=>url.endsWith('0.5.0-preview.apk')))
    assert.ok(links.some(([url])=>url.endsWith('0.5.0-win-x64.zip')))
  } else {
    const base='https://github.com/Arriving2024/wanwei/releases/download/v0.5.0-beta.1/'
    assert.equal(await page.locator('#apk').getAttribute('href'),base+'wanwei-android-0.5.0-preview.apk')
    assert.equal(await page.locator('#windows').getAttribute('href'),base+'wanwei-windows-0.5.0-win-x64.zip')
    assert.ok(links.some(([u])=>u===base+'SHA256SUMS.txt'))
    assert.ok(links.some(([u])=>u.endsWith('/releases/tag/v0.5.0-beta.1')))
  }
  const widths=[1440,1100,971,880,768,761,600,390,360,320]
  for(const width of widths){
    await page.setViewportSize({width,height:910})
    if(channel==='public'){
      assert.equal(await page.locator('.apk-qr img').isVisible(),width>760)
      assert.ok(await page.locator('#apk').isVisible())
      assert.ok(await page.locator('.downloads').evaluate(el=>el.scrollWidth<=el.clientWidth+1))
    }
    const layout=await page.evaluate(()=>({
      width:document.documentElement.scrollWidth,
      text:[...document.querySelectorAll('button,a,input,output')].filter(e=>e.offsetWidth>0 && e.scrollWidth>e.clientWidth+3).map(e=>e.textContent.slice(0,35))
    }))
    assert.ok(layout.width<=width+1,JSON.stringify({engine,channel,width,layout}))
    assert.deepEqual(layout.text,[],JSON.stringify({engine,channel,width,layout}))
  }
  for(const width of [320,1440]) {
    await page.setViewportSize({width,height:910})
    for(const mode of ['cast','share']){
      await page.locator('button[data-mode="'+mode+'"]').click()
      assert.equal(await page.locator('#stage').getAttribute('data-mode'),mode)
      assert.equal(await page.locator('button[data-mode][aria-pressed=true]').count(),1)
    }
    for(const slide of [2,3,1]){
      await page.locator('[data-walk="'+slide+'"]').click()
      assert.equal(await page.locator('#walk'+slide).isVisible(),true)
      assert.equal(await page.locator('.shot:visible').count(),1)
      assert.equal(await page.locator('#shot'+slide+' img').isVisible(),true)
    }
    await page.locator('[data-size="64"]').click()
    await page.locator('#speed').press('Home')
    assert.equal(await page.locator('#duration').innerText(),'3 小时 38 分 28 秒')
    await page.locator('[data-size="1"]').click()
    await page.locator('#speed').press('End')
    assert.equal(await page.locator('#duration').innerText(),'5 秒')
    await page.locator('[data-size="4"]').click()
    await page.locator('#speed').evaluate(el=>{el.value='80'; el.dispatchEvent(new Event('input'))})
    assert.equal(await page.locator('#duration').innerText(),'52 秒')
    const details=page.locator('details').nth(2)
    await details.locator('summary').click()
    assert.ok(await details.locator('p').isVisible())
    await details.locator('summary').click()
    await page.locator('header a[href="#download"]').click()
    assert.equal(new URL(page.url()).hash,'#download')
    assert.ok(await page.locator('.downloads').isVisible())
    await page.locator('footer a[href="#top"]').first().click()
    assert.equal(new URL(page.url()).hash,'#top')
  }
  await page.close()
  assert.deepEqual(errors,[])
  assert.deepEqual([...remote],[])
  console.log('PASS',engine,channel,new URL(url).protocol,'10 widths, navigation, diagrams, guide, estimate, FAQ, download targets and no external requests')
}
;(async()=>{
  assert.deepEqual(fs.readdirSync(root,{recursive:true}).filter(f=>fs.statSync(path.join(root,f)).isFile()).map(f=>f.replaceAll('\\','/')).sort(),expected)
  await new Promise((resolve,reject)=>port.once('error',reject).listen(0,'127.0.0.1',resolve))
  const endpoint='http://127.0.0.1:'+port.address().port+'/wanwei/'
  try {
    for (const engine of ['Edge','WebKit']) {
      const b=engine==='Edge'?await chromium.launch({channel:'msedge',headless:true,args:['--no-proxy-server']}):await webkit.launch({headless:true})
      try {
        await testOne(b,engine,endpoint,'public',endpoint)
        await testOne(b,engine,pathToFileURL(path.join(root,'index.html')).href,'public')
        if(local)await testOne(b,engine,pathToFileURL(path.join(local,'index.html')).href,'local')
      }finally{await b.close()}
    }
  }finally{port.close()}
})().catch(err=>{console.error(err);process.exitCode=1})
