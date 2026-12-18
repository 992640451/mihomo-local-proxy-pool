import assert from 'node:assert/strict'
import { createHash,randomUUID } from 'node:crypto'
import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { readFile,writeFile,readdir,stat,access,rm } from 'node:fs/promises'
import { createServer } from 'node:net'
import { createInterface } from 'node:readline'
import { fileURLToPath } from 'node:url'
import path from 'node:path'

const m5=process.argv.includes('--m5')
const native = m5 || process.argv.includes('--m4')
const stage = native ? 'm4' : 'm3'
const product = native ? 'Proxy Port Manager M4' : 'Proxy Port Manager'
const dist = fileURLToPath(new URL('../../../.artifacts/windows-'+(m5?'m5':stage)+'/',import.meta.url))
const build = path.join(dist,'test-build')
const id = randomUUID().replaceAll('-','')
const env = {...process.env,PPM_SETUP_TEST_ID:id}
const home = path.join(env.LOCALAPPDATA,product,'qa-'+stage,id)
const install = path.join(home,'Programs',product)
const data = path.join(home,product,'desktop-'+stage)
const launcher = path.join(install,'ProxyPortManager.exe')
const setup = path.join(build,'ProxyPortManager-0.1.0-Setup.exe')
const update = path.join(build,'ProxyPortManager-0.2.0.ppm')
const activation = async () => JSON.parse(await readFile(path.join(data,'activation.json'),'utf8'))
const profile = release => path.join(data,'profiles',release.Id)
const program = release => path.join(install,'versions',release.Id)
const exists = file => access(file).then(() => true,() => false)
const options = {env,windowsHide:true,timeout:150000}
async function run(file,args=[],failure,interrupt) {
  const proc = spawn(file,args,options)
  let text = ''
  proc.stdout.setEncoding('utf8')
  proc.stdout.on('data', chunk => {
    text += chunk
    if (interrupt && text.includes(interrupt)) proc.kill()
  })
  proc.stderr.pipe(process.stderr)
  const [code] = await once(proc,'exit')
  if (interrupt) { assert.ok(text.includes(interrupt),text); assert.notEqual(code,0); return }
  if (failure) { assert.equal(code,1,text); assert.match(text,failure) }
  else assert.equal(code,0,text)
}

async function digest(folder) {
  const hash = createHash('sha256')
  for (const name of (await readdir(folder)).sort()) {
    const file = path.join(folder,name)
    hash.update(name)
    hash.update((await stat(file)).isDirectory() ? await digest(file) : await readFile(file))
  }
  return hash.digest('hex')
}

async function windowTest(release, initial) {
  const child = spawn(path.join(install,'versions',release.Id,'ProxyPortManager.exe'),['--verify',id],options)
  const lines = createInterface({input:child.stdout})[Symbol.asyncIterator]()
  child.stderr.pipe(process.stderr)
  async function call(command) {
    if (command) child.stdin.write((typeof command === 'string' ? command : JSON.stringify(command))+'\n')
    const result = await lines.next()
    assert.ok(!result.done,'WPF exited early')
    const {state,notice} = JSON.parse(result.value)
    assert.ok(state,notice)
    assert.equal(state.error,'')
    return state
  }
  try {
    const first = await call()
    if (initial) {
      assert.equal(first.nodes.length,0)
      await call({action:'import',name:'本地迁移样例',source:'proxies: [{name: fixture, type: http, server: 127.0.0.1, port: 29991}]'})
      await call({action:'settings',theme:'dark',scheduled:false,interval:600})
      await run(launcher,['--update',update],/FAILED/)
    } else {
      assert.equal(first.nodes[0].name,'fixture')
      assert.equal(first.interval,600)
    }
    const result = await call({action:'diagnose'})
    assert.deepEqual(result.checks.filter(c => c.status !== 'ok'),[])
    await call('capture 6')
    const done = once(child,'exit')
    child.stdin.end('close\n')
    assert.equal((await done)[0],0)
  } finally { if (child.exitCode === null) child.kill() }
}

console.log('Isolated installation',home)
await run(setup)
let state = await activation()
const old = state.Current
assert.equal(old.Version,'0.1.0')
const originalProgram = await digest(program(old))
assert.ok(await exists(path.join(home,product+'.lnk')))
const desktopLink=path.join(home,'Desktop',product+'.lnk')
assert.equal(await exists(desktopLink),native)
await windowTest(old,true)
const original = await digest(profile(old))
console.log('PASS setup, shortcut, installed WPF, database checks, lock refusal')
const damaged = path.join(home,'invalid.ppm')
const bytes = await readFile(update)
const signatureOffset = 12 + bytes.readInt32LE(4)
for (const [index,reason] of [[signatureOffset,/签名/],[bytes.length-10,/摘要/]]) {
  bytes[index]^=1
  await writeFile(damaged,bytes)
  await run(launcher,['--update',damaged],reason)
  bytes[index]^=1
}
await rm(damaged)
await run(launcher,['--update',path.join(build,'ProxyPortManager-0.1.0.ppm')],/高于/)
assert.equal((await activation()).Current.Id,old.Id)
console.log('PASS signature, SHA-256 and downgrade protection')
await run(launcher,['--update',update],null,'正在准备程序')
assert.equal((await activation()).Current.Id,old.Id)
assert.ok(await exists(path.join(data,'staging.txt')))
const blocker = createServer()
blocker.listen(m5?29881:29781,'127.0.0.1')
await once(blocker,'listening')
try { await run(launcher,['--update',update],/启动检查/) }
finally { blocker.close() }
assert.ok(!await exists(path.join(data,'staging.txt')))
assert.deepEqual(await readdir(path.join(install,'versions')),[old.Id])
assert.equal(await digest(profile(old)),original)
console.log('PASS interrupted staging, failed readiness and exact original data')
await run(launcher,['--update',update])
state = await activation()
assert.equal(state.Current.Version,'0.2.0')
assert.notEqual(await digest(program(state.Current)),originalProgram)
assert.equal(state.Previous.Id,old.Id)
await windowTest(state.Current,false)
const extra = path.join(profile(state.Current),'post-upgrade.txt')
await writeFile(extra,'keep')
const damagedBackup = path.join(profile(old),'unexpected-file')
await writeFile(damagedBackup,'tamper')
await run(launcher,['--rollback'],/回退点/)
assert.equal((await activation()).Current.Id,state.Current.Id)
await rm(damagedBackup)
await run(launcher,['--rollback'])
const restored = (await activation()).Current
assert.equal(restored.Version,old.Version)
assert.equal(await digest(program(restored)),originalProgram)
assert.equal(await digest(profile(restored)),original)
assert.equal(await readFile(extra,'utf8'),'keep')
console.log('PASS upgrade, changed-backup refusal, byte-exact rollback and retention of newer changes')
await run(launcher,['--uninstall'])
assert.ok(!await exists(install))
assert.ok(!await exists(path.join(home,product+'.lnk')))
assert.ok(!await exists(desktopLink))
assert.equal(await digest(profile(restored)),original)
console.log('PASS uninstall retains user data')
