import { randomBytes } from 'node:crypto'
import { mkdir, rm } from 'node:fs/promises'
import { createServer } from 'node:net'
import { createSocket } from 'node:dgram'
import { once } from 'node:events'
import path from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { SubscriptionStore } from './server/subscriptions/store.mjs'
import { SubscriptionService } from './server/subscriptions/service.mjs'
import { CoreSupervisor } from './server/runtime/coreSupervisor.mjs'
import { applyEmbeddedPort, applyEmbeddedSubscriptionChange, deleteEmbeddedPort, embeddedListeners,
  ensureEmbeddedCore, exportEmbeddedCoreState, restoreEmbeddedCoreState } from './server/embeddedCore.mjs'
import { checkLocalPort } from './server/devices/service.mjs'
import { probeProxyEgress } from './server/egressProbe.mjs'
import { DesktopAdb, DesktopDevices } from './devices.mjs'

const host = '127.0.0.1'
const strategies = ['select', 'fallback', 'url-test', 'consistent-hashing', 'round-robin']
export class UserError extends Error {}
export function requireValue(value, message) { if (!value) throw new UserError(message) }

export async function checkFree(port, udp = true) {
  const server = createServer()
  const socket = createSocket('udp4')
  try {
    server.listen(port, host)
    await once(server, 'listening')
    if (udp) {
      socket.bind(port, host)
      await once(socket, 'listening')
    }
  } catch { throw new UserError('本机端口 ' + port + ' 已被占用或不可用，未接管原服务。') }
  finally {
    if (server.listening) server.close()
    if (udp) socket.close()
  }
}

async function waitForPort(port) {
  for (let i = 0; i < 12; i++) {
    try { await checkLocalPort(port); return } catch { await delay(100) }
  }
  throw new UserError('端口 ' + port + ' 未能开始监听，请检查端口冲突。')
}

export class DesktopManager {
  constructor({ directory, executable, masterKey, adb, onExit, readOnlyDevices = false, controllerPort = 29484, firstPort = 29500 }) {
    this.allowedPort = port => Number.isInteger(port) && port >= firstPort && port < firstPort + 100
    this.controllerPort = controllerPort
    this.strategies = strategies
    this.directory = directory
    this.masterKey = masterKey
    this.readOnlyDevices = readOnlyDevices
    this.source = path.join(directory, 'core')
    const configPath = path.join(this.source, 'config.yaml')
    const controllerAddress = host + ':' + controllerPort
    this.options = {
      configPath, controllerConfigPath: configPath, statePath: path.join(directory, 'pools.json'),
      controllerAddress, controllerUrl: 'http://' + controllerAddress,
      controllerSecret: randomBytes(32).toString('hex'), listenerHost: host, portRanges: firstPort + '-' + (firstPort + 99),
      definitionProvider: () => this.store.definitions({ includeOrphaned: true, includeDisabled: true }),
      dnsSources: () => this.store.activeDnsSources(),
      // No desktop entry monitoring or production client profile reads in M1.
      entrySync: { apply() {} },
    }
    this.core = new CoreSupervisor({ dataDir: this.source, executable, logFile: path.join(directory, 'mihomo.log'),
      controllerUrl: this.options.controllerUrl, secret: this.options.controllerSecret, onExit })
    this.devices = new DesktopDevices(path.join(directory, 'devices.json'),
      async () => ({ listeners: await this.listeners() }), adb || new DesktopAdb(readOnlyDevices, controllerPort + 1))
    this.options.deviceService = this.devices
    this.rows = []
    this.probes = new Map()
  }

  listeners() { return embeddedListeners(this.source, this.options) }

  async openData() {
    this.store = new SubscriptionStore({ filename: path.join(this.directory, 'subscriptions.sqlite'), masterKey: this.masterKey })
    this.subscriptions = new SubscriptionService({ store: this.store, fetchOptions: { timeoutMs: 18000 } })
    await this.subscriptions.initialize()
    this.subscriptions.applyChange = change => applyEmbeddedSubscriptionChange(this.source, change, this.options)
  }

  async start() {
    await mkdir(this.source, { recursive: true })
    if (!this.checking) await this.devices.initialize()
    await checkFree(this.controllerPort, false)
    await this.openData()
    const pools = await this.listeners()
    for (const pool of pools) {
      requireValue(this.allowedPort(pool.port), '桌面端口配置超出隔离范围。')
      if (pool.enabled) await checkFree(pool.port)
    }
    await ensureEmbeddedCore(this.source, this.options)
    const status = await this.core.start()
    this.version = status.version
    await Promise.all(pools.filter(p => p.enabled).map(p => waitForPort(p.port)))
    if (this.devices.active.length) await this.scan()
  }

  async scan() {
    this.scanError = ''
    try { this.rows = await this.devices.inspect() } catch (error) {
      this.scanError = error.code === 'ADB_NOT_FOUND' ? error.message : '无法读取设备，请检查 MuMu 或 USB 调试授权。'
      this.rows = this.devices.active.map(item => ({ id: item.deviceId, name: item.name, port: item.port, state: 'pending' }))
    }
  }

  async snapshot() {
    const nodes = this.store.definitions().map(({ id, provider, providerId, raw }) =>
      ({ id, provider, providerId, name: raw.name, type: raw.type }))
    const active = new Map(nodes.map(node => [node.id, node]))
    const pools = (await this.listeners()).map(p => ({
      port: p.port, protocol: p.protocol, enabled: p.enabled, strategy: p.strategy, ids: p.nodeIds,
      name: active.get(p.nodeId)?.name || p.configuredNodeName || '节点已失效',
      stale: p.nodeIds.some(id => !active.has(id)), probe: this.probes.get(p.port) || '',
    }))
    const subscriptions = this.store.list().map(item => ({
      id: item.id, name: item.name, count: item.nodeCount, remote: item.sourceType === 'url',
      enabled: item.enabled, failed: Boolean(item.lastError), updated: item.lastSuccessAt || 0,
      due: (item.lastAttemptAt || item.lastSuccessAt || item.createdAt) + item.refreshIntervalSeconds * 1000,
    }))
    return { nodes, pools, subscriptions, devices: this.rows, scanError: this.scanError,
      bindings: this.devices.active.length, version: this.version, corePid: this.core.child?.pid }
  }

  async savePool(input, previous) {
    const { port, ids, strategy, protocol, enabled } = input
    requireValue(this.allowedPort(port), '请选择范围内的端口 ' + this.options.portRanges)
    requireValue(Boolean(previous) === Boolean(input.edit), previous ? '该端口已有代理池。' : '该代理池已删除。')
    requireValue(this.strategies.includes(strategy) && ['HTTP', 'SOCKS5', 'Mixed'].includes(protocol), '策略或协议无效。')
    requireValue(Array.isArray(ids) && ids.length && ids.length <= 64 && new Set(ids).size === ids.length, '请选择 1–64 个不同节点。')
    requireValue(strategy === 'select' ? ids.length === 1 : ids.length >= 2, '固定节点仅选一个，其他策略至少选择两个。')
    const available = new Set(this.store.definitions().map(item => item.id))
    const unchanged = previous && previous.nodeIds.join() === ids.join()
    requireValue((!enabled && unchanged) || ids.every(id => available.has(id)), '请选择有效的已启用节点。')
    if (enabled && !previous?.enabled) await checkFree(port)
    const before = await exportEmbeddedCoreState(this.options)
    await applyEmbeddedPort({ source: this.source, port, nodeIds: ids, strategy, protocol, enabled, ...this.options })
    if (enabled) {
      try { await waitForPort(port) } catch (error) {
        await restoreEmbeddedCoreState(this.source, before, this.options)
        throw error
      }
    }
  }

  async subscription(input, pools) {
    const { action, id, name, source } = input
    const service = this.subscriptions
    if (action === 'import') {
      requireValue(name?.trim() && source?.trim(), '请填写订阅名称和地址或 YAML。')
      requireValue(Buffer.byteLength(source) <= 5 * 1024 * 1024, '订阅不能超过 5 MB。')
      const data = /^https?:\/\//i.test(source.trim()) ? { url: source.trim() } : { content: source }
      await service.create({ name, ...data })
    } else {
      requireValue(service.list().some(item => item.id === id), '订阅不存在。')
      if (action === 'enableSubscription' && !input.enabled) {
        const ids = new Set(service.nodeIds(id))
        const used = pools.filter(p => p.nodeIds.some(node => ids.has(node)))
        requireValue(!used.length, '请先移除或切换引用此订阅的代理池：' + used.map(p => p.port).join('、'))
      }
      if (action === 'removeSubscription') {
        await service.remove(id)
        if (this.rows.length) await this.scan()
      }
      else if (action === 'refreshSubscription') await service.refresh(id)
      else if (action === 'renameSubscription') await service.update(id, { name })
      else await service.update(id, { enabled: input.enabled })
    }
    this.probes.clear()
  }

  async execute(input) {
    const { action, port, id } = input
    const pools = await this.listeners()
    const pool = pools.find(item => item.port === port)
    switch (action) {
      case 'snapshot': break
      case 'import': case 'refreshSubscription': case 'renameSubscription':
      case 'enableSubscription': case 'removeSubscription':
        await this.subscription(input, pools)
        return '订阅已更新'
      case 'savePool': case 'removePool':
        if (action === 'savePool') {
          requireValue(!this.devices.active.some(b => b.port === port), '请先断开使用此端口的设备。')
          await this.savePool(input, pool)
        } else {
          requireValue(pool && this.allowedPort(port), '代理池不存在。')
          await deleteEmbeddedPort({ source: this.source, port, ...this.options })
          if (this.rows.length) await this.scan()
        }
        this.probes.delete(port)
        return action === 'savePool' ? '代理池已保存' : '已删除代理池'
      case 'probe': {
        requireValue(pool?.enabled, '请先启用代理池。')
        this.probes.delete(port)
        const result = await probeProxyEgress({ host, port, protocol: pool.protocol })
        const summary = result.country + ' · ' + result.ip + ' · ' + result.latencyMs + ' ms'
        this.probes.set(port, summary)
        return summary
      }
      case 'connect': {
        requireValue(!this.readOnlyDevices, '验收模式不允许写入真实设备。')
        requireValue(pool?.enabled && ['Mixed', 'HTTP'].includes(pool.protocol), '请选择启用的 HTTP 或 Mixed 代理池。')
        const valid = new Set(this.store.definitions().map(item => item.id))
        requireValue(pool.nodeIds.every(node => valid.has(node)), '代理池节点已失效。')
        requireValue(!this.devices.active.some(b => b.deviceId === id), '请先完成原连接的清理。')
        try { await this.devices.connect(id, port) } finally { await this.scan() }
        return '已接入 Android 系统 HTTP 代理'
      }
      case 'disconnect': {
        requireValue(this.devices.active.some(b => b.deviceId === id), '设备尚未接入。')
        let result
        try { result = await this.devices.disconnect(id) } finally { await this.scan() }
        return result.pending ? '设备离线，重新上线后将继续恢复' : '已断开并检查代理设置'
      }
      case 'scan': case 'resume':
        if (action === 'resume') await Promise.all(pools.filter(p => p.enabled).map(p => waitForPort(p.port)))
        if (this.devices.active.length) await this.devices.reconcile()
        if (action === 'scan' || this.devices.active.length || this.rows.length) await this.scan()
        break
      default: throw new UserError('不支持的操作。')
    }
    return ''
  }

  closeData() { this.store?.close() }

  async stop() {
    const pending = await this.devices.release()
    try { await this.core.stop() } finally {
      this.closeData()
      await rm(this.options.configPath, { force: true })
    }
    return pending
  }
}
