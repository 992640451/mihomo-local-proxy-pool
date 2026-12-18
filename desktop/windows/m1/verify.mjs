import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { existsSync } from 'node:fs'
import { createServer, get } from 'node:http'
import { connect } from 'node:net'
import { createInterface } from 'node:readline'
import { setTimeout as delay } from 'node:timers/promises'
import { fileURLToPath } from 'node:url'
import path from 'node:path'

const native = process.argv.includes('--m4')
const m2 = native || process.argv.includes('--m2')
const root = new URL('../../../.artifacts/' + (native ? 'windows-m4/test-build/build/payload/' : m2 ? 'windows-m2/' : 'windows-m1/'), import.meta.url)
const { DesktopDevices } = native ? {} : await import(new URL('app/devices.mjs', root))
const { DesktopManager } = native ? {} : await import(new URL('app/manager.mjs', root))
const run = randomUUID().replaceAll('-', '')
const profile = native ? path.join(process.env.LOCALAPPDATA,'Proxy Port Manager','qa',run) : fileURLToPath(new URL('qa/' + run + '/', root))
const executable = fileURLToPath(new URL('ProxyPortManager.exe', root))
const host = '127.0.0.1'
const port = m2 ? 29676 : 29576

async function testRefresh() {
  const manager = new DesktopManager({
    directory: path.join(profile,'refresh'), executable: fileURLToPath(new URL('runtime/mihomo.exe',root)),
    masterKey: Buffer.alloc(32,7).toString('base64'), readOnlyDevices: true,
  })
  try {
    await manager.start()
    let version = 1
    manager.subscriptions.fetchOptions = {
      lookup: async () => ['192.0.2.42'],
      request: async () => version === 3 ? new Response('',{status:503}) : new Response(JSON.stringify({
        proxies: [{name: 'fixture-' + version, type:'http', server:host, port: 29991}],
      })),
    }
    const source = 'https://fixture.invalid/provider?token=never-in-the-UI'
    await manager.execute({action:'import',name:'fixture',source})
    const state = await manager.snapshot()
    const sub = state.subscriptions[0]
    assert.equal(sub.remote,true)
    assert.ok(sub.due > Date.now())
    assert.ok(!JSON.stringify(state).includes('never-in-the-UI'))
    version++
    await manager.execute({action:'refreshSubscription',id:sub.id})
    assert.equal((await manager.snapshot()).nodes[0].name,'fixture-2')
    version++
    await assert.rejects(manager.execute({action:'refreshSubscription',id:sub.id}))
    const after = await manager.snapshot()
    assert.equal(after.nodes[0].name,'fixture-2')
    assert.equal(after.subscriptions[0].failed,true)
    if (m2) {
      const { verifyEntries } = await import('../m2/verify.mjs')
      await verifyEntries(manager)
    }
    console.log('PASS simulated remote subscription refresh, redaction and rollback')
  } finally { await manager.stop() }
}

async function testDevices() {
  const device = { id: 'fixture', serial: 'test', name: '模拟设备', stable: true, state: 'device' }
  const tunnels = new Map([[27900, 17903]])
  let current = '127.0.0.1:17903', visible = true, writes = 0, refused = false
  const adb = {
    async discover() { return visible ? [device] : [] },
    async getProxy() { return current },
    async setProxy(_, value) { writes++; if (refused) throw Error('denied'); current = value },
    async reverseList() { return [...tunnels].map(([a,b]) => 'host-1 tcp:' + a + ' tcp:' + b).join('\n') },
    async addReverse(_, a,b) { writes++; assert.ok(!tunnels.has(a)); tunnels.set(a,b) },
    async removeReverse(_, a) { writes++; tunnels.delete(a) },
  }
  async function open() {
    const service = new DesktopDevices(path.join(profile,'fixture.json'),
      async () => ({ listeners: [{ port, enabled: true, protocol: 'Mixed' }] }), adb)
    service.checkPort = async () => {}
    await service.initialize()
    return service
  }
  let devices = await open()
  const attach = () => devices.connect(device.id,port)
  const status = async () => (await devices.inspect())[0].state
  assert.equal(await status(), 'external')
  await assert.rejects(attach, /外部代理/)
  for (const state of ['unauthorized','offline']) {
    device.state = state
    assert.equal(await status(),state)
    await assert.rejects(attach)
  }
  device.state = 'device'
  device.ambiguous = true
  await assert.rejects(attach)
  device.ambiguous = false
  assert.equal(writes, 0)
  current = 'null'
  refused = true
  await assert.rejects(attach)
  refused = false
  assert.equal(tunnels.size,1)
  await attach()
  assert.equal(await status(),'connected')
  assert.equal(current,'127.0.0.1:27901')
  visible = false
  await devices.reconcile()
  assert.equal(await status(),'offline')
  visible = true
  tunnels.delete(27901)
  await devices.reconcile()
  assert.equal(tunnels.get(27901),port)
  const before = writes
  await devices.reconcile()
  assert.equal(writes,before)
  visible = false
  assert.equal(await devices.release(),1)
  devices = await open()
  assert.equal(await status(),'pending')
  visible = true
  await devices.reconcile()
  assert.equal(current,'null')
  assert.equal(tunnels.size,1)
  await attach()
  devices = await open() // forced stop without release
  assert.equal(current,'null')
  assert.equal(devices.active.length,0)
  await attach()
  current = '127.0.0.1:17903'
  assert.equal(await devices.release(),0)
  assert.equal(current,'127.0.0.1:17903')
  current = ':0'
  await attach()
  tunnels.set(27901,17904)
  assert.equal(await devices.release(),1)
  assert.equal(tunnels.get(27901),17904)
  assert.equal(current,'127.0.0.1:27901')
  tunnels.delete(27901)
  assert.equal(await devices.release(),0)
  assert.equal(current,':0')
  assert.deepEqual([...tunnels],[[27900,17903]])
  console.log('PASS simulated authorization, conflict, rollback, unplug, wake, offline exit and crash recovery')
}

function alive(pid) {
  if (native && pid === 0) return false
  try { process.kill(pid,0); return true } catch { return false }
}

async function listening(port) {
  return new Promise(resolve => {
    const socket = connect(port,host)
    socket.once('connect', () => { socket.destroy(); resolve(true) })
    socket.once('error', () => resolve(false))
  })
}

async function until(condition) {
  for (let i = 0; i < 80; i++) {
    if (await condition()) return
    await delay(100)
  }
  throw Error('Timed out waiting for cleanup')
}

let app, lines, worker, core
async function command(input, fail = false) {
  if (input) app.stdin.write((typeof input === 'string' ? input : JSON.stringify(input)) + '\n')
  let timeout
  try {
    const reply = await Promise.race([lines.next(),new Promise((_,reject) => {
      timeout = setTimeout(() => reject(Error('Desktop reply timeout')), 75000)
    })])
    assert.ok(!reply.done,'Desktop exited early')
    const response = JSON.parse(reply.value)
    if (!response.state) {
      if (fail) return response.notice
      throw Error(response.notice)
    }
    const s = response.state
    worker = response.worker
    if (native) assert.equal(worker,0)
    core = s.corePid
    if (fail) assert.ok(s.error)
    else assert.equal(s.error,'',String(input?.action) + ' ' + s.error)
    return s
  } finally { clearTimeout(timeout) }
}

async function launch(fail = false) {
  app = spawn(executable, ['--verify', run], { stdio: ['pipe','pipe','inherit'] })
  lines = createInterface({ input: app.stdout })[Symbol.asyncIterator]()
  return command(null, fail)
}

async function stop(force = false) {
  const exit = once(app,'exit')
  if (force) app.kill()
  else app.stdin.end('close\n')
  await exit
  await until(async () => !alive(worker) && !alive(core) && !await listening(port) && !await listening(m2 ? 29781 : 29484))
  if (!force) assert.ok(!existsSync(path.join(profile,'core','config.yaml')))
}

async function upstream(body) {
  const server = createServer((req,res) => res.end(body))
  server.on('connect', (req,socket) => {
    socket.on('error', () => {})
    socket.write('HTTP/1.1 200 Connection Established\r\n\r\n')
    socket.once('data', () => setTimeout(() => socket.end('HTTP/1.1 200 OK\r\nContent-Length: ' + body.length + '\r\nConnection: close\r\n\r\n' + body),15))
  })
  server.listen(0,host)
  await once(server,'listening')
  return server
}

function request() {
  return new Promise((resolve,reject) => {
    const req = get({ host,port,agent:false,path:'http://example.invalid/m1',headers:{ Host:'example.invalid' } }, res => {
      let data = ''
      res.on('data', chunk => { data += chunk })
      res.on('end', () => resolve(data))
    })
    req.on('error',reject)
    req.setTimeout(8000, () => req.destroy(Error('Request timeout')))
  })
}

console.log('QA',profile)
if (!native) {
  await testDevices()
  await testRefresh()
}
const first = await upstream('first')
const second = await upstream('second')
try {
  let state = await launch()
  assert.equal(state.nodes.length,0)
  const duplicate = spawn(executable, ['--verify',run], { stdio:'ignore' })
  assert.equal((await once(duplicate,'exit'))[0],0)
  assert.equal((await command({action:'snapshot'})).corePid,state.corePid)
  const nodes = [first,second].map((server,i) => ({ name: '本机测试 ' + (i+1), type:'http',server:host,port:server.address().port }))
  state = await command('form ' + JSON.stringify({proxies:nodes}))
  assert.equal(state.nodes.length,2)
  const id = state.subscriptions[0].id
  await command({action:'renameSubscription',id,name:'本地验证'})
  const ids = nodes.map(n => state.nodes.find(row => row.name === n.name).id)
  const pool = { action:'savePool',port,protocol:'Mixed',strategy:'select',enabled:true,ids:[ids[0]] }
  await command({...pool,port:17903},true)
  state = await command('form pool')
  assert.equal(state.pools[0]?.port, port)
  assert.equal(await request(),'first')
  await command({action:'removeSubscription',id},true)
  pool.edit = true
  pool.ids = [ids[1]]
  await command(pool)
  assert.equal(await request(),'second')
  await command({...pool,enabled:false})
  await until(async () => !await listening(port))
  await command(pool)
  assert.equal(await request(),'second')
  state = await command({action:'scan'})
  console.log('Real device scan (read-only)',state.devices.map(d => d.state),state.scanError)
  await command({action:'connect',id:'fixture',port},true)
  await command({action:'snapshot'})
  for (let i=0;i<4;i++) await command('capture ' + i)
  await command({action:'resume'})
  if (m2) {
    const { verifyFeatures } = await import('../m2/verify.mjs')
    await verifyFeatures({command, until, request, listening, ids, port, pool, root, profile, native})
  }
  console.log('PASS real Mihomo forwarding, switch, disable, re-enable, device write guard, rendering')
  await stop(true)
  state = await launch()
  assert.equal(state.pools[0].port,port)
  assert.equal(await request(),'second')
  await stop()
  const blocker = createServer()
  try {
    blocker.listen(port,host)
    await once(blocker,'listening')
    assert.match(await launch(true),/已被占用/)
    assert.ok(await listening(port))
    app.stdin.end('close\n')
    await once(app,'exit')
  } finally { blocker.close() }
  await launch()
  await command({action:'removePool',port})
  await command({action:'enableSubscription',id,enabled:false})
  await command({action:'enableSubscription',id,enabled:true})
  state = await command({action:'removeSubscription',id})
  assert.equal(state.nodes.length,0)
  await stop()
  console.log('PASS persistence, port conflict refusal, subscription CRUD, crash and normal cleanup')
} finally {
  if (app && app.exitCode === null) app.kill()
  first.close()
  second.close()
}
