import net from 'node:net'
import { deviceError, reverseTarget } from './adb.mjs'
import { normalizeEgressPayload } from '../egressProbe.mjs'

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
    this.discovery = this.adb.discover().then(devices => { this.devices = devices; this.discoveredAt = Date.now(); return devices }).finally(() => { this.discovery = null })
    return this.discovery
  }
  async snapshot() {
    let discoveryError = null
    if (this.supported) {
      try { await this.discover() } catch (error) { discoveryError = error.message; this.devices = [] }
    }
    const catalog = await this.loadCatalog()
    const pools = catalog.listeners.filter(item => !item.isGlobal && item.enabled !== false && ['HTTP', 'MIXED'].includes(String(item.protocol).toUpperCase()) && item.strategy !== 'session-round-robin')
      .map(item => ({ port: item.port, routeName: item.routeName, protocol: item.protocol }))
    return {
      supported: this.supported, discoveryError,
      devices: this.devices.map(({ bootId, ...item }) => item), pools,
      bindings: Object.values(this.store.bindings).map(({ previousProxy, ...binding }) => {
        const state = binding.phase === 'disconnecting' ? 'restore-required' : binding.enabled ? 'waiting' : 'disconnected'
        return { ...binding, ...(this.statuses.get(binding.deviceId) || { state }) }
      }),
    }
  }
  async findDevice(id) {
    const device = (await this.discover(true)).find(item => item.id === id && item.state === 'device')
    if (!device) throw deviceError('设备未连接，请启动并授权模拟器，再刷新设备。', 'DEVICE_NOT_CONNECTED')
    return device
  }
  async requirePool(port) {
    if (!Number.isInteger(port) || port < 1024 || port > 65535) throw deviceError('请选择有效的代理端口池。', 'INVALID_DEVICE_POOL', 400)
    const pool = (await this.loadCatalog()).listeners.find(item => Number(item.port) === port && !item.isGlobal && item.enabled !== false)
    if (!pool || !['HTTP', 'MIXED'].includes(String(pool.protocol).toUpperCase())) throw deviceError('轻量接入需要已启用的 HTTP 或 Mixed 端口池。', 'DEVICE_POOL_UNSUPPORTED')
    if (pool.strategy === 'session-round-robin') throw deviceError('轻量接入暂不支持会话轮换，请选择固定节点、主备切换等端口池。', 'DEVICE_SESSION_UNSUPPORTED')
    await this.checkPort(port)
    return pool
  }
  managedProxy(binding) { return `127.0.0.1:${binding.devicePort}` }
  async establish(device, binding) {
    const current = await this.adb.getProxy(device.serial)
    const managed = this.managedProxy(binding)
    if (current !== managed && current !== binding.previousProxy) throw deviceError('设备代理已被其他操作修改，已暂停自动接入；请断开后重新接入。', 'DEVICE_PROXY_CONFLICT')
    const target = reverseTarget(await this.adb.reverseList(device.serial), binding.devicePort)
    if (target && target !== `tcp:${binding.port}`) throw deviceError('设备接入端口已被其他 ADB 通道使用，请断开冲突通道后重试。', 'DEVICE_REVERSE_CONFLICT')
    if (!target) await this.adb.addReverse(device.serial, binding.devicePort, binding.port)
    if (current !== managed) await this.adb.setProxy(device.serial, managed)
    if (await this.adb.getProxy(device.serial) !== managed) throw deviceError('Android 未接受代理设置，请检查设备权限。', 'DEVICE_PROXY_NOT_APPLIED', 502)
    this.statuses.set(binding.deviceId, { ...this.statuses.get(binding.deviceId), state: 'connected', error: null })
  }
  connect(id, port) { return this.exclusive(async () => {
    if (!this.supported || this.stopping) throw deviceError('设备接入不可用，请检查电脑端桥接服务或便携版。', 'DEVICE_UNSUPPORTED', 501)
    await this.requirePool(port)
    const device = await this.findDevice(id)
    const existing = this.store.bindings[id]
    if (existing && existing.phase !== 'disconnected') {
      if (existing.phase === 'disconnecting' || existing.port !== port) throw deviceError('请先断开当前接入，再更换代理池。', 'DEVICE_ALREADY_BOUND')
      await this.establish(device, existing)
      existing.enabled = true; existing.phase = 'connected'; await this.store.save()
      return { connected: true }
    }
    const previousProxy = await this.adb.getProxy(device.serial)
    // Allocate inside the device namespace; never replace another tool's mapping.
    const mappings = await this.adb.reverseList(device.serial)
    let devicePort = 27900
    while (devicePort < 28000 && (reverseTarget(mappings, devicePort) || previousProxy === `127.0.0.1:${devicePort}`)) devicePort++
    if (devicePort === 28000) throw deviceError('没有空闲的设备接入端口。', 'DEVICE_PORTS_EXHAUSTED')
    const binding = { deviceId: id, name: device.name || device.model, port, devicePort, previousProxy, enabled: true, phase: 'connecting', stable: device.stable, createdAt: new Date().toISOString() }
    this.store.bindings[id] = binding
    // Persist restoration data before touching the device, including interrupted attempts.
    try { await this.store.save() }
    catch (error) {
      if (existing) this.store.bindings[id] = existing
      else delete this.store.bindings[id]
      throw error
    }
    try {
      await this.establish(device, binding)
      binding.phase = 'connected'; await this.store.save()
      return { connected: true }
    } catch (error) {
      binding.enabled = false; binding.phase = 'disconnecting'; await this.store.save()
      try { await this.restore(device, binding) } catch { this.statuses.set(id, { state: 'restore-required', error: '接入失败，原设置尚未完全恢复，请点击“断开并恢复”。' }) }
      throw error
    }
  }) }
  async restore(device, binding) {
    const { serial } = device
    const managed = this.managedProxy(binding)
    // The tunnel and the Android setting can fail independently. Always try to
    // remove our tunnel even when Android refuses to change the proxy.
    try {
      const current = await this.adb.getProxy(serial)
      if (current === managed) {
        await this.adb.setProxy(serial, binding.previousProxy)
        if (await this.adb.getProxy(serial) !== binding.previousProxy) throw deviceError('原代理设置未恢复，请保持设备连接并重试。', 'DEVICE_RESTORE_FAILED', 502)
      }
    } finally {
      const hasTunnel = async () => reverseTarget(await this.adb.reverseList(serial), binding.devicePort) === `tcp:${binding.port}`
      if (await hasTunnel()) {
        await this.adb.removeReverse(serial, binding.devicePort)
        if (await hasTunnel()) throw deviceError('ADB 代理通道仍在运行，请保持设备连接并重试。', 'DEVICE_TUNNEL_REMAINS', 502)
      }
    }
    binding.phase = 'disconnected'
    try { await this.store.save() }
    catch (error) { binding.phase = 'disconnecting'; throw error }
    this.statuses.set(binding.deviceId, { state: 'disconnected' })
  }
  pendingRestore(id, reason) {
    this.statuses.set(id, { state: 'restore-required', error: `尚未确认断开，设备可能仍在使用代理。恢复连接后会自动重试。${reason}` })
  }
  disconnect(id) { return this.exclusive(async () => {
    const binding = this.store.bindings[id]
    if (!binding) throw deviceError('设备尚未接入。', 'DEVICE_BINDING_NOT_FOUND', 404)
    binding.enabled = false; binding.phase = 'disconnecting'
    this.statuses.set(id, { state: 'restore-required' })
    await this.store.save()
    try {
      const device = (await this.discover(true)).find(item => item.id === id && item.state === 'device')
      if (device) await this.restore(device, binding)
      else this.pendingRestore(id, '设备离线。')
    } catch (error) {
      this.pendingRestore(id, error.message)
      throw error
    }
    return { disconnected: binding.phase === 'disconnected', pending: binding.phase !== 'disconnected' }
  }) }
  verify(id) { return this.exclusive(async () => {
    const binding = this.store.bindings[id]
    if (!binding?.enabled || binding.phase !== 'connected') throw deviceError('请先接入设备，再验证出口。', 'DEVICE_NOT_CONNECTED')
    await this.requirePool(binding.port)
    const device = await this.findDevice(id)
    await this.establish(device, binding)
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
        if (!binding.enabled) this.pendingRestore(binding.deviceId, error.message)
        else this.statuses.set(binding.deviceId, { state: 'waiting', error: error.message })
      }
      return
    }
    for (const binding of bindings) {
      const device = devices.find(item => item.id === binding.deviceId && item.state === 'device')
      if (!device) {
        if (!binding.enabled) this.pendingRestore(binding.deviceId, '设备离线。')
        else this.statuses.set(binding.deviceId, { state: 'waiting', error: '等待设备连接' })
        continue
      }
      try {
        if (!binding.enabled || binding.phase === 'disconnecting') await this.restore(device, binding)
        else {
          await this.requirePool(binding.port)
          await this.establish(device, binding)
          if (binding.phase !== 'connected') { binding.phase = 'connected'; await this.store.save() }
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
      const bindings = Object.values(this.store.bindings).filter(item => item.phase !== 'disconnected')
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
