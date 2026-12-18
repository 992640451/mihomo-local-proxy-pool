// Verify the final signed artifacts in the installer's per-run test scope.
import {spawn,execFile} from 'node:child_process'
import {promisify} from 'node:util'
import {createHash,randomUUID} from 'node:crypto'
import {once} from 'node:events'
import {createInterface} from 'node:readline'
import assert from 'node:assert/strict'
import {access,readFile,readdir} from 'node:fs/promises'
import path from 'node:path'
import {fileURLToPath} from 'node:url'

const m7=process.argv.includes('--m7')
const dist=fileURLToPath(new URL('../../../.artifacts/windows-m4/',import.meta.url))
const version=process.argv[2] || JSON.parse(await readFile(new URL('../../../package.json',import.meta.url))).version
assert.match(version,/^\d+\.\d+\.\d+$/)
const base=path.join(m7?path.resolve(dist,'../windows-m7'):dist,'ProxyPortManager-'+version)
const id=randomUUID().replaceAll('-','')
const product='Proxy Port Manager M4'
const home=path.join(process.env.LOCALAPPDATA,product,'qa-m4',id)
const install=path.join(home,'Programs','Proxy Port Manager')
const launcher=path.join(install,'ProxyPortManager.exe')
const data=path.join(home,product,'desktop-m4')
const opts={env:{...process.env,PPM_SETUP_TEST_ID:id},windowsHide:true,timeout:120000}
for(const file of [base+'-Setup.exe',base+'.ppm']) {
  const digest=createHash('sha256').update(await readFile(file)).digest('hex')
  assert.equal(digest,(await readFile(file+'.sha256','ascii')).split(/\s/)[0])
}
const run=promisify(execFile)
await run(base+'-Setup.exe',[],opts)
try {
  const state=JSON.parse(await readFile(path.join(data,'activation.json'),'utf8'))
  assert.equal(state.Current.Version,version)
  const folder=path.join(install,'versions',state.Current.Id)
  const files=await readdir(folder,{recursive:true})
  assert.deepEqual(files.filter(name=>/\.(?:m?js|cmd)$|node_modules|node\.exe/i.test(name)),[])
  const app=spawn(path.join(folder,'ProxyPortManager.exe'),['--verify',id],opts)
  const ended=once(app,'exit')
  const lines=createInterface({input:app.stdout})[Symbol.asyncIterator]()
  try {
    const first=JSON.parse((await lines.next()).value)
    assert.ok(first.state,first.notice)
    if (m7) {
      assert.equal(first.displayedVersion,'v'+version)
      console.log('PASS installed WPF version label',first.displayedVersion)
    }
    assert.equal(first.worker,0)
    assert.ok(first.state.corePid>0)
    app.stdin.write('{"action":"diagnose"}\n')
    const checks=JSON.parse((await lines.next()).value).state.checks
    assert.equal(checks.filter(c=>c.name.endsWith('.sqlite')).length,7)
    assert.ok(checks.every(c=>c.status==='ok'))
    app.stdin.end('close\n')
    assert.equal((await ended)[0],0)
  } finally { if(app.exitCode===null) {app.kill();await ended} }
  await assert.rejects(run(launcher,['--update',path.join(dist,'test-build','ProxyPortManager-0.2.0.ppm')],opts),
    err=>err.code===1 && /签名/.test(err.stdout))
  console.log('PASS',version,'digests, genuine installer, scoped key refusal, no host JS, WPF and 7 databases')
} finally {
  await run(launcher,['--uninstall'],opts)
  await assert.rejects(access(install))
  console.log('PASS removed isolated release installation')
}
