import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { createInterface } from 'node:readline'
import { createServer } from 'node:net'
import { createServer as httpServer, get } from 'node:http'
import { fileURLToPath } from 'node:url'
import { setTimeout as delay } from 'node:timers/promises'
import assert from 'node:assert/strict'

const exe = fileURLToPath(new URL('../../.artifacts/windows-m0/ProxyPortManager.exe', import.meta.url))
const host = '127.0.0.1'
const ports = [29473, 29474, 29475]

async function timed(operation, description, ms = 26000) {
  let timer
  try {
    return await Promise.race([operation, new Promise((_, reject) => {
      timer = setTimeout(() => reject(new Error('Timeout: ' + description)), ms)
    })])
  } finally { clearTimeout(timer) }
}

async function bind(port, server = createServer()) {
  server.listen({ port, host, exclusive: true })
  await once(server, 'listening')
  return server
}

async function checkReleased(pids = []) {
  for (let retry = 0; ; retry++) {
    try {
      for (const pid of pids) {
        assert.throws(() => process.kill(pid, 0), { code: 'ESRCH' }, 'Still alive: ' + pid)
      }
      for (const port of ports) {
        const server = await bind(port)
        await new Promise(resolve => server.close(resolve))
      }
      return
    } catch (error) {
      if (retry >= 30) throw error
      await delay(100)
    }
  }
}

function launch() {
  const child = spawn(exe, ['--verify'], { windowsHide: true, stdio: ['pipe', 'pipe', 'inherit'] })
  const exit = once(child, 'exit').then(([code]) => code)
  const events = createInterface({ input: child.stdout })[Symbol.asyncIterator]()
  const send = command => child.stdin.write(command + '\n')
  async function expect(action) {
    const { value, done } = await timed(events.next(), action)
    assert(!done, 'Desktop exited before ' + action + '. Close any other M0 instance before testing.')
    const report = JSON.parse(value)
    assert.equal(report.action, action, value)
    return report
  }
  async function ready() {
    await expect('starting')
    const { worker, core } = await expect('ready')
    assert(worker > 0 && core > 0)
    return [worker, core]
  }
  async function close(command = 'exit') {
    if (command === 'kill') child.kill()
    else {
      send(command)
      await expect('stopping')
    }
    const code = await timed(exit, 'process exit')
    if (command !== 'kill') assert.equal(code, 0)
  }
  return { child, exit, send, expect, ready, close }
}

async function run(test) {
  const app = launch()
  try { await test(app) }
  finally {
    if (app.child.exitCode == null && !app.child.signalCode) app.child.kill()
    await timed(app.exit, 'test cleanup')
  }
}

async function checkIsolation() {
  let hit = false
  const decoy = await bind(0, httpServer((req, res) => { hit = true; res.end('unexpected') }))
  try {
    await new Promise(resolve => {
      const destination = host + ':' + decoy.address().port
      const request = get({ host, port: ports[2], path: 'http://' + destination + '/',
        headers: { Host: destination }, agent: false, signal: AbortSignal.timeout(1500) },
      res => { res.resume(); res.on('end', resolve) })
      request.on('error', resolve)
    })
    assert(!hit, 'Test pool allowed traffic to a different destination')
  } finally { decoy.close() }
}

await checkReleased()
for (const port of ports) {
  const occupied = await bind(port)
  try {
    await run(async app => {
      await app.expect('starting')
      const failure = await app.expect('failed')
      assert(failure.detail.includes(String(port)), failure.detail)
      assert(occupied.listening)
      app.send('exit')
      assert.equal(await timed(app.exit, 'conflict exit'), 0)
    })
  } finally { occupied.close() }
}
console.log('PASS all three port conflicts')

await run(async app => {
  const first = await app.ready()
  await checkIsolation()
  app.send('capture')
  await app.expect('captured')
  app.send('minimize')
  await app.expect('hidden')
  await run(async second => assert.equal(await timed(second.exit, 'single instance'), 0))
  await app.expect('activated')
  app.send('minimize')
  await app.expect('hidden')
  app.send('tray-open')
  await app.expect('activated')
  app.send('probe')
  await app.expect('checking')
  const result = await app.expect('ready')
  assert.deepEqual(first, [result.worker, result.core])
  app.send('toggle')
  await app.expect('stopping')
  await app.expect('stopped')
  await checkReleased(first)
  app.send('toggle')
  const restarted = await app.ready()
  await app.close('tray-exit')
  await checkReleased(restarted)
})
console.log('PASS isolated forwarding, activation, tray, probe, stop/restart')

for (const command of ['exit', 'kill']) {
  await run(async app => {
    const { worker } = await app.expect('starting')
    await app.close(command)
    await checkReleased([worker])
  })
}
console.log('PASS normal and forced shutdown during startup')

for (const index of [0, 1]) {
  await run(async app => {
    const pids = await app.ready()
    process.kill(pids[index])
    await app.expect('failed')
    await checkReleased(pids)
    app.send('toggle')
    const restarted = await app.ready()
    await app.close()
    await checkReleased(restarted)
  })
}
console.log('PASS worker/core failures and manual retry')

for (let i = 1; i <= 20; i++) {
  await run(async app => {
    const pids = await app.ready()
    await app.close(i % 2 ? 'exit' : 'tray-exit')
    await checkReleased(pids)
  })
  console.log('PASS cycle ' + i + '/20')
}
await run(async app => {
  const pids = await app.ready()
  await app.close('kill')
  await checkReleased(pids)
})
console.log('PASS forced host termination after readiness')
await run(async app => {
  const pids = await app.ready()
  await app.close()
  await checkReleased(pids)
})
console.log('PASS clean relaunch after forced termination')
