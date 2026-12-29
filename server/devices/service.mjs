import net from 'node:net'
import { randomBytes } from 'node:crypto'
import { deviceError, reverseTarget } from './adb.mjs'
import { normalizeEgressPayload } from '../egressProbe.mjs'

const temporarilyUnavailable = error => ['BRIDGE_OFFLINE', 'ADB_NOT_FOUND', 'ADB_COMMAND_FAILED'].includes(error.code)

// Android can replace a missing proxy setting with its disabled value on reboot.
function sameProxy(a, b) {
  return a === b || ([':0', 'null'].includes(a) && [':0', 'null'].includes(b))
}

export function checkLocalPort(port) {
  return new Promise((resolve, reject) => {
    const socket = net.createConnection({ host: '127.0.0.1', port })
    socket.setTimeout(2000)
    socket.once('connect', () => { socket.destroy(); resolve() })
    const fail = () => { socket.destroy(); reject(deviceError('所选代理端口不可连接，请先启动 Mihomo 或检测端口池。', 'DEVICE_POOL_UNREACHABLE', 502)) }
    socket.once('error', fail); socket.once('timeout', fail)
  })
}

export class DeviceService {
  constructor({ adb, store, loadCatalog, checkPort = checkLocalPort, intervalMs = 10000, supported = true }) {
    Object.assign(this, { adb, store, loadCatalog, checkPort, intervalMs, supported })
    this.queue = Promise.resolve()
    this.devices = []
    this.discoveredAt = 0
    this.discovery = null
    this.discoveryFailures = 0
    this.statuses = new Map()
    this.timer = null
    this.stopping = false
  }
  exclusive(operation) {
    const result = this.queue.then(operation)
    this.queue = result.catch(() => {})
    return result
  }
  async discover(force = false) {
    if (this.discovery) return this.discovery
    if (!force && this.discoveredAt && Date.now() - this.discoveredAt < 4000) return this.devices
    this.discovery = this.adb.discover().then(devices => {
      this.devices = devices
      this.discoveredAt = Date.now()
      this.discoveryFailures = 0
      return devices
    }).catch(error => {
      this.devices = []
      this.discoveredAt = 0
      this.discoveryFailures++
      throw error
    }).finally(() => { this.discovery = null })
    return this.discovery
  }
  async snapshot() {
    let discoveryError = null, recovering = false
    if (this.supported) {
      try { await this.discover() } catch (error) {
        recovering = temporarilyUnavailable(error) && this.discoveryFailures < 3
        if (!recovering) discoveryError = error.message
      }
    }
    const catalog = await this.loadCatalog()
    const pools = catalog.listeners.filter(item => !item.isGlobal && item.enabled !== false && ['HTTP', 'MIXED'].includes(String(item.protocol).toUpperCase()) && item.strategy !== 'session-round-robin')
      .map(item => ({ port: item.port, routeName: item.routeName, protocol: item.protocol }))
    return {
      supported: this.supported, discoveryError, recovering,
      devices: this.devices.map(({ bootId, ...item }) => item), pools,
      bindings: Object.values(this.store.bindings).map(({ previousProxy, tunnelKey, forgetAfterRestore, ...binding }) => {
        if (binding.enabled && !this.devices.some(device => device.id === binding.deviceId && device.state === 'device')) {
          return { ...binding, state: 'waiting' }
        }
        let state = binding.enabled ? 'waiting' : 'disconnected'
        if (binding.phase === 'disconnecting') state = binding.nextPort ? 'queued' : 'restore-required'
        return { ...binding, ...(this.statuses.get(binding.deviceId) || { state }) }
      }),
    }
  }
  async findDevice(id) {
    const device = (await this.discover(true)).find(item => item.id === id && item.state === 'device')
    if (!device) throw deviceError('设备未连接，请启动并授权模拟器，再刷新设备。', 'DEVICE_NOT_CONNECTED')
    return device
  }
  async requirePool(port, { checkReachability = true, mode = 'light' } = {}) {
    if (!Number.isInteger(port) || port < 1024 || port > 65535) throw deviceError('请选择有效的代理端口池。', 'INVALID_DEVICE_POOL', 400)
    const pool = (await this.loadCatalog()).listeners.find(item => Number(item.port) === port && !item.isGlobal && item.enabled !== false)
    if (mode === 'tun' && (String(pool?.protocol).toUpperCase() !== 'MIXED' || port < 17900 || port > 17999)) {
      throw deviceError('整机模式需要已启用的 Mixed 代理池（17900–17999）。', 'TUN_POOL_UNSUPPORTED')
    }
    if (!pool || !['HTTP', 'MIXED'].includes(String(pool.protocol).toUpperCase())) throw deviceError('轻量接入需要已启用的 HTTP 或 Mixed 端口池。', 'DEVICE_POOL_UNSUPPORTED')
    if (pool.strategy === 'session-round-robin') throw deviceError('设备接入暂不支持会话轮换，请选择固定节点、主备切换等端口池。', 'DEVICE_SESSION_UNSUPPORTED')
    if (checkReachability) await this.checkPort(port)
    return pool
  }
  managedProxy(binding) { return `127.0.0.1:${binding.devicePort}` }
  async establish(device, binding) {
    const current = await this.adb.getProxy(device.serial)
    if (binding.mode === 'tun') {
      const disabled = sameProxy(current, ':0')
      if (!disabled && current !== binding.previousProxy) throw deviceError('设备代理已被其他操作修改，请断开后重新接入。', 'DEVICE_PROXY_CONFLICT')
      await this.adb.tunnel(device.serial, binding.port, binding.tunnelKey, 'start')
      if (!disabled) {
        if (await this.adb.getProxy(device.serial) !== current) throw deviceError('接入期间系统代理发生变化。', 'DEVICE_PROXY_CONFLICT')
        await this.adb.setProxy(device.serial, ':0')
        if (!sameProxy(await this.adb.getProxy(device.serial), ':0')) throw deviceError('无法暂停 Android 系统代理。', 'DEVICE_PROXY_NOT_APPLIED', 502)
      }
      this.statuses.set(binding.deviceId, { state: 'connected' })
      return
    }
    const managed = this.managedProxy(binding)
    if (current !== managed && !sameProxy(current, binding.previousProxy)) throw deviceError('设备代理已被其他操作修改，已暂停自动接入；请断开后重新接入。', 'DEVICE_PROXY_CONFLICT')
    const target = reverseTarget(await this.adb.reverseList(device.serial), binding.devicePort)
    if (target && target !== `tcp:${binding.port}`) throw deviceError('设备接入端口已被其他 ADB 通道使用，请断开冲突通道后重试。', 'DEVICE_REVERSE_CONFLICT')
    if (!target) await this.adb.addReverse(device.serial, binding.devicePort, binding.port)
    if (current !== managed) await this.adb.setProxy(device.serial, managed)
    if (await this.adb.getProxy(device.serial) !== managed) throw deviceError('Android 未接受代理设置，请检查设备权限。', 'DEVICE_PROXY_NOT_APPLIED', 502)
    this.statuses.set(binding.deviceId, { ...this.statuses.get(binding.deviceId), state: 'connected', error: null })
  }
  async saveBinding(binding) {
    const id = binding.deviceId
    const previous = this.store.bindings[id]
    if (binding.forgetAfterRestore && binding.phase === 'disconnected' && !binding.enabled) delete this.store.bindings[id]
    else this.store.bindings[id] = binding
    try { await this.store.save() }
    catch (error) {
      if (previous) this.store.bindings[id] = previous
      else delete this.store.bindings[id]
      throw error
    }
  }
  connect(id, port, mode = 'light') { return this.exclusive(async () => {
    if (!['light', 'tun'].includes(mode)) throw deviceError('请选择有效的代理模式。', 'INVALID_DEVICE_MODE', 400)
    if (!this.supported || this.stopping) throw deviceError('设备接入不可用，请检查电脑端桥接服务或便携版。', 'DEVICE_UNSUPPORTED', 501)
    const existing = this.store.bindings[id]
    if (existing && existing.phase !== 'disconnected' && (existing.mode || 'light') !== mode) {
      throw deviceError('请先断开并恢复原设置，再切换代理模式。', 'DEVICE_ALREADY_BOUND')
    }
    if (existing?.phase === 'disconnecting') {
      if (mode === 'tun') throw deviceError('请等待整机 VPN 清理完成。', 'TUN_CLEANING')
      // Keep the old port until its tunnel has been checked, even across restarts.
      await this.requirePool(port, { checkReachability: false })
      await this.saveBinding({ ...existing, nextPort: port })
      this.pendingRestore(id)
      this.reconcile().catch(() => {})
      return { connected: false, pending: true }
    }
    await this.requirePool(port, { mode })
    const device = await this.findDevice(id)
    if (mode === 'tun' && !device.canTunnel) throw deviceError('整机模式需要已核验的本机模拟器和 Android 10 或更高版本，请检查电脑端桥接版本。', 'TUN_DEVICE_UNSUPPORTED')
    if (existing && existing.phase !== 'disconnected') {
      if (existing.port !== port) throw deviceError('请先断开当前接入，再更换代理池。', 'DEVICE_ALREADY_BOUND')
      await this.establish(device, existing)
      existing.enabled = true; existing.phase = 'connected'; await this.store.save()
      return { connected: true }
    }
    const previousProxy = await this.adb.getProxy(device.serial)
    const binding = { deviceId: id, name: device.name || device.model, port, mode, previousProxy, enabled: true, phase: 'connecting', stable: device.stable, createdAt: new Date().toISOString() }
    let companion
    if (mode === 'tun') {
      binding.tunnelKey = randomBytes(32).toString('hex')
      // Install only for a user-initiated new connection, before changing any network settings.
      companion = await this.adb.tunnel(device.serial, port, binding.tunnelKey, 'prepare')
    } else {
      // Allocate inside the device namespace; never replace another tool's mapping.
      const mappings = await this.adb.reverseList(device.serial)
      let devicePort = 27900
      while (devicePort < 28000 && (reverseTarget(mappings, devicePort) || previousProxy === `127.0.0.1:${devicePort}`)) devicePort++
      if (devicePort === 28000) throw deviceError('没有空闲的设备接入端口。', 'DEVICE_PORTS_EXHAUSTED')
      binding.devicePort = devicePort
    }
    // Persist restoration data before changing the proxy or starting a VPN.
    await this.saveBinding(binding)
    try {
      await this.establish(device, binding)
      binding.phase = 'connected'; await this.store.save()
      return companion ? { connected: true, companion } : { connected: true }
    } catch (error) {
      binding.enabled = false; binding.phase = 'disconnecting'; await this.store.save()
      try { await this.restore(device, binding) } catch { this.statuses.set(id, { state: 'restore-required', error: '接入失败，原设置尚未完全恢复，请点击“断开并恢复”。' }) }
      throw error
    }
  }) }
  async restore(device, binding) {
    const { serial } = device
    if (binding.mode === 'tun') {
      const current = await this.adb.getProxy(serial)
      if (sameProxy(current, ':0') && current !== binding.previousProxy) {
        await this.adb.setProxy(serial, binding.previousProxy)
        if (!sameProxy(await this.adb.getProxy(serial), binding.previousProxy)) throw deviceError('原代理设置未恢复，请重试。', 'DEVICE_RESTORE_FAILED', 502)
      }
      await this.adb.tunnel(serial, binding.port, binding.tunnelKey, 'stop')
      const restored = { ...binding, phase: 'disconnected' }
      if (!binding.enabled) delete restored.tunnelKey
      await this.saveBinding(restored)
      this.statuses.set(binding.deviceId, { state: restored.enabled ? 'waiting' : 'disconnected' })
      return restored
    }
    const managed = this.managedProxy(binding)
    // The tunnel and the Android setting can fail independently. Always try to
    // remove our tunnel even when Android refuses to change the proxy.
    try {
      const current = await this.adb.getProxy(serial)
      if (current === managed) {
        await this.adb.setProxy(serial, binding.previousProxy)
        if (!sameProxy(await this.adb.getProxy(serial), binding.previousProxy)) throw deviceError('原代理设置未恢复，请保持设备连接并重试。', 'DEVICE_RESTORE_FAILED', 502)
      }
    } finally {
      const hasTunnel = async () => reverseTarget(await this.adb.reverseList(serial), binding.devicePort) === `tcp:${binding.port}`
      if (await hasTunnel()) {
        await this.adb.removeReverse(serial, binding.devicePort)
        if (await hasTunnel()) throw deviceError('ADB 代理通道仍在运行，请保持设备连接并重试。', 'DEVICE_TUNNEL_REMAINS', 502)
      }
    }
    const { nextPort, ...restored } = binding
    restored.phase = 'disconnected'
    if (nextPort) {
      restored.port = nextPort
      restored.enabled = true
      delete restored.forgetAfterRestore
    }
    await this.saveBinding(restored)
    this.statuses.set(binding.deviceId, { state: restored.enabled ? 'waiting' : 'disconnected' })
    return restored
  }
  pendingRestore(id, reason) {
    const state = this.store.bindings[id].nextPort ? 'queued' : 'restore-required'
    this.statuses.set(id, { state, error: reason ? `尚未确认断开，设备可能仍在使用代理。恢复连接后会自动重试。${reason}` : null })
  }
  // Keep restoration data until Android confirms cleanup, even across a restart.
  disconnectPorts(ports) { return this.exclusive(async () => {
    for (const existing of Object.values(this.store.bindings)) {
      const affected = ports.has(existing.port)
      const cancelNext = ports.has(existing.nextPort)
      if (!affected && !cancelNext) continue
      const binding = { ...existing }
      if (cancelNext) delete binding.nextPort
      // A queued move to an unrelated port must still finish after restoration.
      if (binding.nextPort) continue
      if (!affected) {
        await this.saveBinding(binding)
        this.pendingRestore(binding.deviceId)
        continue
      }
      binding.forgetAfterRestore = true
      if (binding.phase === 'disconnected') await this.saveBinding({ ...binding, enabled: false })
      else await this.disconnectBinding(binding)
    }
  }) }
  disconnect(id) { return this.exclusive(async () => {
    const existing = this.store.bindings[id]
    if (!existing) throw deviceError('设备尚未接入。', 'DEVICE_BINDING_NOT_FOUND', 404)
    return this.disconnectBinding({ ...existing })
  }) }
  async disconnectBinding(binding) {
    const id = binding.deviceId
    binding.enabled = false
    binding.phase = 'disconnecting'
    delete binding.nextPort
    await this.saveBinding(binding)
    this.pendingRestore(id)
    try {
      const device = (await this.discover(true)).find(item => item.id === id && item.state === 'device')
      if (device) {
        await this.restore(device, binding)
        return { disconnected: true, pending: false }
      }
    } catch (error) {
      if (temporarilyUnavailable(error)) return { disconnected: false, pending: true }
      this.pendingRestore(id, error.message)
      if (binding.forgetAfterRestore) return { disconnected: false, pending: true }
      throw error
    }
    return { disconnected: false, pending: true }
  }
  diagnose(id, port, mode) { return this.exclusive(async () => {
    const binding = this.store.bindings[id]
    if (binding?.mode === 'tun' && binding.phase !== 'disconnected') throw deviceError('整机模式请使用「验证整机出口」。', 'TUN_ACTIVE')
    if (!['compare','lab'].includes(mode)) throw deviceError('无效的检测类型。', 'INVALID_DIAGNOSTIC', 400)
    const device = await this.findDevice(id)
    await this.requirePool(port, { checkReachability: false })
    return this.adb.diagnose(device.serial, port, mode)
  }) }
  verify(id) { return this.exclusive(async () => {
    const binding = this.store.bindings[id]
    if (!binding?.enabled || binding.phase !== 'connected') throw deviceError('请先接入设备，再验证出口。', 'DEVICE_NOT_CONNECTED')
    await this.requirePool(binding.port, { mode: binding.mode })
    const device = await this.findDevice(id)
    await this.establish(device, binding)
    if (binding.mode === 'tun') {
      const result = await this.adb.tunnel(device.serial, binding.port, binding.tunnelKey, 'verify')
      this.statuses.set(id, { state: 'connected', verification: result })
      return result
    }
    const started = Date.now()
    // Some emulator ADB builds expand CRLF into CRCRLF even without a PTY.
    const response = (await this.adb.probe(device.serial, binding.devicePort)).replace(/\r+\n/g, '\n')
    const separator = '\n\n'
    if (!/^HTTP\/1\.[01] 200\b/.test(response) || !response.includes(separator)) throw deviceError('设备侧出口验证失败。设置已接入，请检查节点或稍后重试。', 'DEVICE_VERIFY_FAILED', 502)
    let egress
    try { egress = normalizeEgressPayload(JSON.parse(response.slice(response.indexOf(separator) + separator.length))) }
    catch { throw deviceError('设备出口查询未返回有效结果，请稍后重试。', 'DEVICE_VERIFY_FAILED', 502) }
    const verification = { ...egress, latencyMs: Date.now() - started, checkedAt: new Date().toISOString() }
    this.statuses.set(id, { state: 'connected', verification })
    return verification
  }) }
  reconcile() { return this.exclusive(async () => {
    const bindings = Object.values(this.store.bindings).filter(item => item.enabled || item.phase === 'disconnecting')
    if (!bindings.length || this.stopping) return
    let devices
    try { devices = await this.discover(true) } catch (error) {
      for (const binding of bindings) {
        if (!binding.enabled) this.pendingRestore(binding.deviceId, temporarilyUnavailable(error) ? null : error.message)
        else this.statuses.set(binding.deviceId, { state: 'waiting' })
      }
      return
    }
    for (const saved of bindings) {
      let binding = saved
      const device = devices.find(item => item.id === saved.deviceId && item.state === 'device')
      if (!device) {
        if (!binding.enabled) this.pendingRestore(binding.deviceId)
        else this.statuses.set(binding.deviceId, { state: 'waiting' })
        continue
      }
      try {
        if (binding.phase === 'disconnecting') binding = await this.restore(device, binding)
        if (binding.enabled && !this.stopping) {
          await this.requirePool(binding.port, { mode: binding.mode })
          if (binding.phase === 'disconnected') {
            binding = { ...binding, phase: 'connecting' }
            await this.saveBinding(binding)
          }
          await this.establish(device, binding)
          if (binding.phase !== 'connected') await this.saveBinding({ ...binding, phase: 'connected' })
        }
      } catch (error) {
        if (!binding.enabled) this.pendingRestore(binding.deviceId, error.message)
        else this.statuses.set(binding.deviceId, { state: 'error', error: error.message })
      }
    }
  }) }
  start() {
    if (this.timer || !this.supported) return
    this.stopping = false
    this.reconcile().catch(() => {})
    this.timer = setInterval(() => { if (!this.monitoring) { this.monitoring = this.reconcile().catch(() => {}).finally(() => { this.monitoring = null }) } }, this.intervalMs)
    this.timer.unref()
  }
  async stop() {
    this.stopping = true; clearInterval(this.timer); this.timer = null
    await this.exclusive(async () => {
      // A manager restart must not drop the Android VPN and expose direct traffic.
      const bindings = Object.values(this.store.bindings).filter(item => item.phase !== 'disconnected' && !(item.enabled && item.mode === 'tun'))
      if (!bindings.length) return
      let devices
      try { devices = await this.discover(true) } catch { return }
      for (const binding of bindings) {
        const device = devices.find(item => item.id === binding.deviceId && item.state === 'device')
        if (device) await this.restore(device, binding).catch(() => {})
      }
    })
  }
}
