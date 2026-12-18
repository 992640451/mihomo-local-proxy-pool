import assert from 'node:assert/strict'
import {spawn,execFile} from 'node:child_process'
import {once} from 'node:events'
import {randomUUID} from 'node:crypto'
import {createInterface} from 'node:readline'
import {fileURLToPath} from 'node:url'
import {promisify} from 'node:util'
import {setTimeout as wait} from 'node:timers/promises'
import {connect} from 'node:net'

const exe=fileURLToPath(new URL('../../../.artifacts/windows-m4/test-build/build/payload/ProxyPortManager.exe',import.meta.url))
const run=randomUUID().replaceAll('-','')
const alive=pid=>{try{process.kill(pid,0);return true}catch{return false}}
function listening(port) {
  return new Promise(resolve=>{
    const socket=connect(port,'127.0.0.1')
    socket.on('error',()=>resolve(false))
    socket.on('connect',()=>{socket.destroy();resolve(true)})
  })
}
async function children(pid) {
  const script='Get-CimInstance Win32_Process -Filter "ParentProcessId='+pid+'" | ForEach-Object { $_.Name + " " + $_.ProcessId }'
  const {stdout}=await promisify(execFile)('powershell.exe',['-NoProfile','-NonInteractive','-Command',script],{windowsHide:true})
  return stdout.trim()
}
for (let i=0;i<20;i++) {
  const app=spawn(exe,['--verify',run],{windowsHide:true,timeout:50000,stdio:['pipe','pipe','inherit']})
  const exit=once(app,'exit')
  try {
    const lines=createInterface({input:app.stdout})[Symbol.asyncIterator]()
    const first=JSON.parse((await lines.next()).value)
    assert.ok(first.state,first.notice)
    assert.equal(first.worker,0)
    const core=first.state.corePid
    assert.ok(alive(core))
    if (i===0 || i===19) {
      assert.equal(await children(app.pid),'mihomo.exe '+core)
      assert.equal(await children(core),'')
    }
    if(i%2) app.kill()
    else app.stdin.end('close\n')
    const [code]=await exit
    if(i%2===0) assert.equal(code,0)
    for(let retry=0;retry<60 && alive(core);retry++) await wait(100)
    assert.ok(!alive(core))
    assert.ok(!await listening(29781))
  } finally { if (app.exitCode===null) app.kill() }
}
console.log('PASS 20 launches, 10 normal exits, 10 forced exits, PID tree, port and profile reuse')
