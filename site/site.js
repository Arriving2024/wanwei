'use strict'
const byId = id => document.getElementById(id)
function choices(attribute, effect) {
  const buttons = [...document.querySelectorAll('button[data-' + attribute + ']')]
  for (const button of buttons) {
    button.addEventListener('click', () => {
      buttons.forEach(other => other.setAttribute('aria-pressed', String(other === button)))
      effect(button.dataset[attribute])
    })
  }
}

choices('mode', mode => {
  byId('stage').dataset.mode = mode
  byId('mode-copy').textContent = mode === 'cast' ? '投屏示意 · 不采集屏幕' : '收发示意 · 不读取文件'
})
choices('walk', value => {
  for (const index of ['1','2','3']) {
    byId('walk' + index).hidden = value !== index
    byId('shot' + index).hidden = value !== index
  }
  byId('screencap').textContent = ['Windows 预览版界面','安卓模拟器界面','Windows 投屏实验界面'][Number(value)-1] + ' · 0.5.0'
})

const speed = byId('speed')
let gib = 4
function estimate() {
  const rate = Number(speed.value)
  const mib = gib * 1024
  const seconds = Math.ceil(mib / rate)
  const values = [Math.floor(seconds/3600), Math.floor(seconds/60)%60, seconds%60]
  const units = ['小时','分','秒']
  byId('duration').value = values.map((v,i) => v ? v + ' ' + units[i] : '').filter(Boolean).join(' ')
  byId('rate').value = rate + ' MiB/s'
  speed.setAttribute('aria-valuetext', rate + ' MiB/s')
  byId('formula').textContent = mib.toLocaleString('en-US') + ' MiB ÷ ' + rate + ' MiB/s ' + (mib % rate ? '≈ ' : '= ') + seconds.toLocaleString('en-US') + ' 秒'
}
choices('size', value => {
  gib = Number(value)
  estimate()
})
speed.addEventListener('input', estimate)
estimate()
