import assert from 'node:assert/strict'
import test from 'node:test'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import path from 'node:path'
import os from 'node:os'
import { AdbClient, deviceError, parseDevices, reverseTarget, runFile } from '../server/devices/adb.mjs'
import { DeviceStore } from '../server/devices/store.mjs'
import { DeviceService } from '../server/devices/service.mjs'

async function fixture(t, { previous = 'null', strategy = 'select', protocol = 'Mixed' } = {}) {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'ppm-devices-'))
  t.after(() => rm(directory, { recursive: true, force: true }))
  const store = new DeviceStore(path.join(directory, 'devices.json')); await store.initialize()
  const device = { id: 'a'.repeat(24), name: 'MuMu', canTunnel: false, serial: 'emulator-5554', state: 'device', stable: true }
  let online = true, proxy = previous, target = null, failSetting = false
  const calls = []
  const adb = {
    discover: async () => online ? [device] : [],
    getProxy: async () => proxy,
    setProxy: async (_serial, value) => {
      assert.ok(store.bindings[device.id], 'persist restoration record before device mutation')
      const persisted = JSON.parse(await readFile(store.filename, 'utf8'))
      assert.equal(persisted.bindings[device.id].previousProxy, previous)
      if (failSetting && value !== previous) throw new Error('setting failed')
      calls.push(['proxy', value]); proxy = value
    },
    reverseList: async () => target ? `UsbFfs tcp:27900 ${target}` : '',
    addReverse: async (serial, port, hostPort) => { calls.push(['add', serial, port, hostPort]); target = `tcp:${hostPort}` },
    removeReverse: async (serial, port) => { calls.push(['remove', serial, port]); target = null },
    probe: async (serial, port) => { calls.push(['probe', serial, port]); return 'HTTP/1.0 200 OK\r\r\nContent-Type: application/json\r\r\n\r\r\n{"ip":"192.0.2.1","country_code":"JP"}' },
  }
  const loadCatalog = async () => ({ listeners: [17900, 17901].map(port => ({ port, protocol, strategy, enabled: true })) })
  const service = new DeviceService({ adb, store, loadCatalog, checkPort: async () => {} })
  return { service, store, device, adb, calls, get proxy() { return proxy }, get target() { return target }, setProxy: value => { proxy = value }, setTarget: value => { target = value }, setOnline: value => { online = value }, failSetting: () => { failSetting = true } }
}

test('TUN pauses and restores HTTP without changing reverse mappings or exposing its key', async t => {
  const f = await fixture(t, { previous: '127.0.0.1:17903' })
  const { service, device, adb, store, calls } = f
  device.serial = '127.0.0.1:16384'
  f.device.canTunnel = true
  f.setTarget('tcp:17903')
  const events = []
  adb.tunnel = async (serial, port, key, action) => {
    assert.equal(serial, device.serial)
    assert.equal(port, 17900)
    assert.match(key, /^[a-f0-9]{64}$/)
    events.push([action, f.proxy])
    if (action === 'prepare') {
      assert.equal(store.bindings[device.id], undefined)
      return { installed: ['PPM Network Lab'], warning: 'probe unavailable' }
    }
    assert.equal(key, store.bindings[device.id].tunnelKey)
    if (action === 'verify') return { vpn: 'yes', socket: 'BR', https: 'BR' }
  }
  const result = await service.connect(device.id, 17900, 'tun')
  assert.deepEqual(result.companion, { installed: ['PPM Network Lab'], warning: 'probe unavailable' })
  assert.equal(f.proxy, ':0')
  const snapshot = await service.snapshot()
  assert.equal(snapshot.bindings[0].mode, 'tun')
  assert.ok(!JSON.stringify(snapshot).includes(store.bindings[device.id].tunnelKey))
  await assert.rejects(service.connect(device.id, 17900), { code: 'DEVICE_ALREADY_BOUND' })
  await assert.rejects(service.diagnose(device.id, 17900, 'lab'), { code: 'TUN_ACTIVE' })
  await service.reconcile()
  assert.equal((await service.verify(device.id)).socket, 'BR')
  await service.stop()
  assert.equal(f.proxy, ':0')
  f.setOnline(false)
  assert.equal((await service.disconnect(device.id)).pending, true)
  f.setOnline(true)
  service.stopping = false
  await service.reconcile()
  assert.deepEqual(events.map(([action]) => action), ['prepare','start','start','start','verify','stop'])
  assert.equal(events.at(-1)[1], '127.0.0.1:17903')
  assert.equal(f.target, 'tcp:17903')
  assert.deepEqual(calls, [['proxy', ':0'], ['proxy', '127.0.0.1:17903']])
  assert.equal(store.bindings[device.id].tunnelKey, undefined)
})

test('TUN rejects unsupported modes, ports and devices, and cleans up a failed start', async t => {
  const f = await fixture(t)
  const { service, device, adb, store } = f
  await assert.rejects(service.connect(device.id, 17900, 'other'), { code: 'INVALID_DEVICE_MODE' })
  await assert.rejects(service.connect(device.id, 17900, 'tun'), { code: 'TUN_DEVICE_UNSUPPORTED' })
  const http = await fixture(t, { protocol: 'HTTP' })
  await assert.rejects(http.service.connect(http.device.id, 17900, 'tun'), { code: 'TUN_POOL_UNSUPPORTED' })
  device.serial = '127.0.0.1:16384'
  f.device.canTunnel = true
  const actions = []
  adb.tunnel = async (_, port, key, action) => {
    actions.push(action)
    if (action === 'start') throw deviceError('not authorized', 'TUN_PERMISSION')
  }
  await assert.rejects(service.connect(device.id,17900,'tun'), { code: 'TUN_PERMISSION' })
  assert.deepEqual(actions, ['prepare','start','stop'])
  assert.equal(store.bindings[device.id].phase, 'disconnected')
  assert.equal(f.proxy, 'null')
  await service.connect(device.id,17900)
  assert.equal(f.proxy, '127.0.0.1:27900')
  assert.deepEqual(actions, ['prepare','start','stop'])
})

test('failed TUN app preparation leaves saved settings and device network untouched', async t => {
  const f = await fixture(t, { previous: '127.0.0.1:8080' })
  f.device.serial = '127.0.0.1:16384'
  f.device.canTunnel = true
  f.adb.tunnel = async (_, port, key, action) => {
    assert.equal(action,'prepare')
    throw deviceError('missing APK','TUN_APK_FILE_MISSING')
  }
  await assert.rejects(f.service.connect(f.device.id, 17900, 'tun'), { code: 'TUN_APK_FILE_MISSING' })
  assert.deepEqual(f.store.bindings, {})
  assert.deepEqual(f.calls, [])
  assert.equal(f.proxy, '127.0.0.1:8080')
})

test('diagnostics check the selected pool and device without requiring a saved binding', async t => {
  const { service, device, adb, calls, store } = await fixture(t)
  adb.diagnose = async (...args) => { calls.push(args); return { comparison:'same' } }
  await assert.rejects(service.diagnose(device.id,17900,'unknown'), { status:400 })
  await assert.rejects(service.diagnose(device.id,17922,'lab'), { code:'DEVICE_POOL_UNSUPPORTED', status:409 })
  await assert.rejects(service.diagnose('other',17900,'compare'), { status:409 })
  assert.deepEqual(await service.diagnose(device.id,17900,'compare'), { comparison:'same' })
  assert.deepEqual(calls, [[device.serial,17900,'compare']])
  assert.deepEqual(store.bindings,{})
})

test('ADB parsing separates ready, unauthorized and offline devices; reverse parser matches exact port', () => {
  assert.deepEqual(parseDevices('List of devices attached\n127.0.0.1:16384 device product:p model:MuMu_Android\nemulator-5554 unauthorized\nusb-device offline'), [
    { serial: '127.0.0.1:16384', state: 'device', model: 'MuMu Android' },
    { serial: 'emulator-5554', state: 'unauthorized', model: 'Android 设备' },
    { serial: 'usb-device', state: 'offline', model: 'Android 设备' },
  ])
  assert.equal(reverseTarget('UsbFfs tcp:27900 tcp:17900\nUsbFfs tcp:27901 tcp:17901', 27900), 'tcp:17900')
  assert.equal(reverseTarget('UsbFfs tcp:127900 tcp:17900', 27900), null)
})

test('two ADB aliases for the same boot are merged without exposing Android ID', async () => {
  const adb = new AdbClient({ platform: 'linux' })
  adb.locate = async () => 'adb'
  adb.command = async () => 'List of devices attached\n127.0.0.1:16384 device model:MuMu\nemulator-5554 device model:MuMu'
  adb.shell = async () => 'abcdef12345\n12345678-1234-1234-1234-123456789012\n15'
  const devices = await adb.discover()
  assert.equal(devices.length, 1)
  assert.equal(devices[0].aliases.length, 2)
  assert.equal(JSON.stringify(devices).includes('abcdef12345'), false)
})

test('connect saves original proxy, verifies from Android, and disconnect restores only its own changes', async t => {
  const f = await fixture(t, { previous: '10.0.0.1:8888' })
  await f.service.connect(f.device.id, 17900)
  assert.equal(f.proxy, '127.0.0.1:27900')
  assert.equal(f.target, 'tcp:17900')
  const result = await f.service.verify(f.device.id)
  assert.equal(result.ip, '192.0.2.1')
  assert.deepEqual(f.calls.find(call => call[0] === 'probe'), ['probe', f.device.serial, 27900])
  assert.equal(JSON.stringify(await f.service.snapshot()).includes('10.0.0.1'), false)
  await f.service.reconcile()
  assert.equal((await f.service.snapshot()).bindings[0].verification.ip, result.ip)
  await f.service.disconnect(f.device.id)
  assert.equal(f.proxy, '10.0.0.1:8888')
  assert.equal(f.target, null)
})

test('reconnect recreates lost mapping and survives manager restart with the original setting intact', async t => {
  const f = await fixture(t)
  await f.service.connect(f.device.id, 17900)
  f.setTarget(null)
  await f.service.reconcile()
  assert.equal(f.target, 'tcp:17900')
  await f.service.stop()
  assert.equal(f.proxy, 'null')
  assert.equal(f.store.bindings[f.device.id].enabled, true)
  const reloaded = new DeviceStore(f.store.filename); await reloaded.initialize()
  f.service.store = reloaded; f.service.stopping = false
  await f.service.reconcile()
  assert.equal(f.proxy, '127.0.0.1:27900')
  await f.service.disconnect(f.device.id)
  assert.equal(f.proxy, 'null')
})

test('manual proxy changes are preserved and auto-reconnect reports a conflict', async t => {
  const f = await fixture(t)
  await f.service.connect(f.device.id, 17900)
  f.setProxy('10.1.1.1:1234')
  await f.service.reconcile()
  assert.equal(f.proxy, '10.1.1.1:1234')
  assert.equal((await f.service.snapshot()).bindings[0].state, 'error')
  await f.service.disconnect(f.device.id)
  assert.equal(f.proxy, '10.1.1.1:1234')
})

test('failed connect rolls back its mapping and preserves the restoration record', async t => {
  const f = await fixture(t); f.failSetting()
  await assert.rejects(f.service.connect(f.device.id, 17900), /setting failed/)
  assert.equal(f.proxy, 'null'); assert.equal(f.target, null)
  assert.equal(f.store.bindings[f.device.id].enabled, false)
})

test('a failed initial state write cannot leave an auto-connect intent in memory', async t => {
  const f = await fixture(t)
  f.store.save = async () => { throw new Error('disk full') }
  await assert.rejects(f.service.connect(f.device.id, 17900), /disk full/)
  assert.equal(f.store.bindings[f.device.id], undefined)
  await f.service.reconcile()
  assert.equal(f.calls.length, 0)
})

test('disconnect while offline persists cleanup until the device returns', async t => {
  const f = await fixture(t)
  await f.service.connect(f.device.id, 17900)
  f.setOnline(false)
  assert.equal((await f.service.disconnect(f.device.id)).pending, true)
  assert.equal(f.store.bindings[f.device.id].enabled, false)
  f.setOnline(true)
  await f.service.reconcile()
  assert.equal(f.proxy, 'null'); assert.equal(f.target, null)
  assert.equal(f.store.bindings[f.device.id].phase, 'disconnected')
})

test('port removal restores the previous device proxy and forgets only matching bindings', async t => {
  const f = await fixture(t, { previous: '127.0.0.1:17903' })
  await f.service.connect(f.device.id, 17900)
  await f.service.disconnectPorts(new Set([17901]))
  assert.equal(f.target, 'tcp:17900')
  await f.service.disconnectPorts(new Set([17900]))
  assert.equal(f.target, null)
  assert.equal(f.proxy, '127.0.0.1:17903')
  assert.deepEqual(f.store.bindings, {})
})

test('deletion cancels queued access and completes offline cleanup across restart', async t => {
  const f = await fixture(t)
  const id = f.device.id
  await f.service.connect(id, 17900)
  f.setOnline(false)
  await f.service.disconnect(id)
  await f.service.connect(id, 17901)
  assert.equal(f.store.bindings[id].nextPort, 17901)
  await f.service.disconnectPorts(new Set([17901]))
  assert.equal(f.store.bindings[id].nextPort, undefined)
  await f.service.disconnectPorts(new Set([17900]))
  const store = new DeviceStore(f.store.filename)
  await store.initialize()
  f.service.store = store
  assert.equal(store.bindings[id].enabled, false)
  assert.equal(store.bindings[id].phase, 'disconnecting')
  f.setOnline(true)
  await f.service.reconcile()
  assert.equal(f.proxy, 'null')
  assert.equal(f.target, null)
  assert.deepEqual(store.bindings, {})
})

test('bridge outage keeps cleanup pending across restart until the bridge returns', async t => {
  const f = await fixture(t, { previous: ':0' })
  await f.service.connect(f.device.id, 17900)
  const discover = f.adb.discover
  f.adb.discover = async () => { throw new Error('bridge offline') }
  await assert.rejects(f.service.disconnect(f.device.id), /bridge offline/)
  const pending = (await f.service.snapshot()).bindings[0]
  assert.equal(pending.enabled, false)
  assert.equal(pending.state, 'restore-required')
  assert.match(pending.error, /可能仍在使用代理/)
  assert.equal(f.target, 'tcp:17900')
  const store = new DeviceStore(f.store.filename)
  await store.initialize()
  f.service.store = store
  f.service.statuses.clear()
  assert.equal((await f.service.snapshot()).bindings[0].state, 'restore-required')
  await f.service.reconcile()
  assert.equal((await f.service.snapshot()).bindings[0].state, 'restore-required')
  f.adb.discover = discover
  await f.service.reconcile()
  assert.equal(f.proxy, ':0')
  assert.equal(f.target, null)
  assert.equal((await f.service.snapshot()).bindings[0].state, 'disconnected')
})

test('disconnect checks removal and retries a tunnel left behind by ADB', async t => {
  const f = await fixture(t)
  await f.service.connect(f.device.id, 17900)
  const remove = f.adb.removeReverse
  f.adb.removeReverse = async () => {}
  await assert.rejects(f.service.disconnect(f.device.id), { code: 'DEVICE_TUNNEL_REMAINS' })
  assert.equal(f.proxy, 'null')
  assert.equal(f.store.bindings[f.device.id].phase, 'disconnecting')
  f.adb.removeReverse = remove
  await f.service.reconcile()
  assert.equal(f.target, null)
  assert.equal(f.store.bindings[f.device.id].phase, 'disconnected')
})

test('bridge failures accept the disconnect, escalate after retries and clear on recovery', async t => {
  const f = await fixture(t)
  const id = f.device.id
  await f.service.connect(id, 17900)
  const discover = f.adb.discover
  f.adb.discover = async () => { throw deviceError('bridge unavailable', 'BRIDGE_OFFLINE', 503) }
  assert.deepEqual(await f.service.disconnect(id), { pending: true, disconnected: false })
  const retry = await f.service.snapshot()
  assert.equal(retry.recovering, true)
  assert.equal(retry.discoveryError, null)
  assert.equal(retry.bindings[0].error, null)
  assert.equal((await f.service.snapshot()).discoveryError, 'bridge unavailable')
  f.adb.discover = discover
  await f.service.reconcile()
  const recovered = await f.service.snapshot()
  assert.equal(recovered.recovering, false)
  assert.equal(recovered.discoveryError, null)
  assert.equal(recovered.bindings[0].state, 'disconnected')
})

test('offline pool switch survives restart, restores first and uses only the last request', async t => {
  const f = await fixture(t)
  const id = f.device.id
  await f.service.connect(id, 17900)
  f.setOnline(false)
  await f.service.disconnect(id)
  const checked = []
  f.service.checkPort = async port => { checked.push(port) }
  await f.service.connect(id, 17900)
  assert.deepEqual(await f.service.connect(id, 17901), { connected: false, pending: true })
  await f.service.queue
  assert.deepEqual(checked, [])
  const store = new DeviceStore(f.store.filename)
  await store.initialize()
  f.service.store = store
  f.service.statuses.clear()
  const pending = (await f.service.snapshot()).bindings[0]
  assert.equal(pending.state, 'queued')
  assert.equal(pending.nextPort, 17901)
  assert.equal(pending.port, 17900)
  assert.equal(f.target, 'tcp:17900')
  f.setOnline(true)
  await f.service.reconcile()
  assert.deepEqual(f.calls.slice(2), [
    ['proxy', 'null'], ['remove', f.device.serial, 27900],
    ['add', f.device.serial, 27900, 17901], ['proxy', '127.0.0.1:27900'],
  ])
  assert.deepEqual(checked, [17901])
  assert.equal(store.bindings[id].nextPort, undefined)
  assert.equal(store.bindings[id].phase, 'connected')
  assert.equal(f.target, 'tcp:17901')
  await f.service.disconnect(id)
  assert.equal(f.proxy, 'null')
})

test('canceling a queued connection still cleans up, failed writes do not change intent', async t => {
  const f = await fixture(t)
  const id = f.device.id
  await f.service.connect(id, 17900)
  f.setOnline(false)
  await f.service.disconnect(id)
  await assert.rejects(f.service.connect(id, 18000), { code: 'DEVICE_POOL_UNSUPPORTED' })
  const save = f.store.save
  f.store.save = async () => { throw new Error('full') }
  await assert.rejects(f.service.connect(id, 17901), /full/)
  assert.equal(f.store.bindings[id].nextPort, undefined)
  f.store.save = save
  await f.service.connect(id, 17901)
  await f.service.disconnect(id)
  f.setOnline(true)
  await f.service.reconcile()
  assert.equal(f.store.bindings[id].phase, 'disconnected')
  assert.equal(f.store.bindings[id].enabled, false)
  assert.equal(f.store.bindings[id].nextPort, undefined)
  assert.equal(f.target, null)
  assert.equal(f.proxy, 'null')
})

test('failed cleanup blocks queued connection and manual proxy changes remain protected', async t => {
  const f = await fixture(t)
  const id = f.device.id
  await f.service.connect(id, 17900)
  f.setOnline(false)
  await f.service.disconnect(id)
  await f.service.connect(id, 17901)
  await f.service.queue
  f.setOnline(true)
  const remove = f.adb.removeReverse
  f.adb.removeReverse = async () => {}
  await f.service.reconcile()
  assert.equal(f.target, 'tcp:17900')
  assert.equal(f.store.bindings[id].nextPort, 17901)
  f.adb.removeReverse = remove
  f.setProxy('10.1.1.1:1234')
  await f.service.reconcile()
  assert.equal(f.target, null)
  assert.equal(f.proxy, '10.1.1.1:1234')
  assert.equal((await f.service.snapshot()).bindings[0].state, 'error')
})

test('MuMu reboot can reset a missing proxy to :0 before automatic reconnect', async t => {
  const f = await fixture(t)
  await f.service.connect(f.device.id, 17900)
  f.setOnline(false)
  await f.service.reconcile()
  assert.equal((await f.service.snapshot()).bindings[0].state, 'waiting')
  f.setProxy(':0')
  f.setTarget(null)
  f.setOnline(true)
  await f.service.reconcile()
  assert.equal(f.proxy, '127.0.0.1:27900')
  assert.equal(f.target, 'tcp:17900')
})

test('a failed proxy restore still tears down the tunnel and retries the setting', async t => {
  const f = await fixture(t)
  await f.service.connect(f.device.id, 17900)
  const set = f.adb.setProxy
  f.adb.setProxy = async () => {}
  await assert.rejects(f.service.disconnect(f.device.id), { code: 'DEVICE_RESTORE_FAILED' })
  assert.equal(f.target, null)
  assert.equal((await f.service.snapshot()).bindings[0].state, 'restore-required')
  f.adb.setProxy = set
  await f.service.reconcile()
  assert.equal(f.proxy, 'null')
  assert.equal(f.store.bindings[f.device.id].phase, 'disconnected')
})

test('a foreign reverse mapping is never replaced or removed', async t => {
  const f = await fixture(t)
  await f.service.connect(f.device.id, 17900)
  f.setTarget('tcp:18000')
  await f.service.reconcile()
  assert.equal(f.target, 'tcp:18000')
  await f.service.disconnect(f.device.id)
  assert.equal(f.target, 'tcp:18000')
  assert.equal(f.proxy, 'null')
})

test('SOCKS-only and session-round-robin pools are rejected before device changes', async t => {
  for (const options of [{ protocol: 'SOCKS5' }, { strategy: 'session-round-robin' }]) {
    const f = await fixture(t, options)
    await assert.rejects(f.service.connect(f.device.id, 17900), { code: options.protocol ? 'DEVICE_POOL_UNSUPPORTED' : 'DEVICE_SESSION_UNSUPPORTED' })
    assert.equal(f.calls.length, 0)
  }
})

test('ADB restores quoted proxy strings as data, and deletes an originally absent setting', async () => {
  const adb = new AdbClient(); const calls = []
  adb.command = async args => { calls.push(args); return '' }
  await adb.setProxy('device', "server'$(echo secret):8888")
  assert.equal(calls[0][4], "settings put global http_proxy 'server'\\''$(echo secret):8888'")
  await adb.setProxy('device', 'null')
  assert.equal(calls[1][4], 'settings put global http_proxy :0 && settings delete global http_proxy')
})

test('device probe keeps stdin open until the network command replies', async () => {
  const output = await runFile(process.execPath, ['-e', "process.stdin.once('data', data => { if (!data.toString().endsWith('\\r\\n\\r\\n')) process.exit(2); setTimeout(() => { process.stdout.write('HTTP/1.0 200 OK'); process.exit(0) }, 20) })"], 2000, 'GET / HTTP/1.0\r\n\r\n')
  assert.equal(output, 'HTTP/1.0 200 OK')
})
