// Use the installed shared server only. --verify cannot start a private ADB,
// install an APK, change Android settings, or start a VPN.
import {spawn} from 'node:child_process'
import {randomUUID} from 'node:crypto'
import {once} from 'node:events'
import {createInterface} from 'node:readline'
import {fileURLToPath} from 'node:url'
import assert from 'node:assert/strict'
const id=randomUUID().replaceAll('-','')
const exe=process.argv.slice(2).find(arg=>!arg.startsWith('--'))||fileURLToPath(new URL('../../../../.artifacts/windows-m5/build/payload/ProxyPortManager.exe',import.meta.url))
const proc=spawn(exe,['--verify',id],{windowsHide:true})
const exited=once(proc,'exit')
const lines=createInterface({input:proc.stdout})[Symbol.asyncIterator]()
async function step(op){
  if(op)proc.stdin.write((typeof op==='string'?op:JSON.stringify(op))+'\n')
  const line=await lines.next()
  assert(!line.done)
  const {state}=JSON.parse(line.value)
  assert(state && !state.error)
  return state
}
try{
  await step()
  const s=await step({action:'scan'})
  console.log('Read-only devices',s.devices.map(d=>({platform:d.Platform,state:d.state,android:d.android,tun:d.CanTunnel})))
  assert.equal(s.bindings,0)
  if(process.argv.includes('--expect-bluestacks')) {
    const active=s.devices.filter(d=>d.verifiedBlueStacks)
    assert.ok(active.length>0,'No verified BlueStacks instance')
    for(const d of active) {
      assert.equal(d.Platform,'BlueStacks')
      assert.equal(d.CanTunnel,parseInt(d.android,10)>=10)
      assert.equal(s.devices.filter(x=>x.boot===d.boot).length,1,'Duplicate ADB transport')
    }
  }
  if(process.argv.includes('--expect-busy')) assert(s.devices.some(d=>d.mumu && d.state==='vpnBusy'))
  await step('capture 3')
  const d=await step({action:'diagnose'})
  assert(d.checks.every(x=>x.status==='ok'))
  console.log('PASS WPF device page and diagnostics',id)
}finally{
  if(proc.exitCode===null)proc.stdin.end('close\n')
  assert.equal((await exited)[0],0)
}
