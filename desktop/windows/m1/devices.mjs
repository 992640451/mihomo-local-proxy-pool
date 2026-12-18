import { AdbClient, deviceError, reverseTarget } from './server/devices/adb.mjs'
import { DeviceStore } from './server/devices/store.mjs'
import { DeviceService, checkLocalPort } from './server/devices/service.mjs'
import { spawn } from 'node:child_process'
import { setTimeout as delay } from 'node:timers/promises'

const isClear = value => value === 'null' || value === ':0' || value === ''
const isActive = item => item && item.phase !== 'disconnected'

// Never intentionally start or stop the shared server. If MuMu has no server
// running, keep an isolated foreground child in the same Windows job.
export class DesktopAdb extends AdbClient {
  constructor(readOnly = false, privatePort = 29485) {
    super()
    this.readOnly = readOnly
    this.privatePort = privatePort
  }

  async selectServer() {
    if (!this.child) {
      try { await checkLocalPort(5037); return [] } catch {}
      if (this.readOnly) throw deviceError('未检测到本机 ADB 服务。', 'ADB_NOT_FOUND')
      const occupied = await checkLocalPort(this.privatePort).then(() => true, () => false)
      if (occupied) throw deviceError('独立 ADB 端口 ' + this.privatePort + ' 已占用，请检查后刷新。', 'ADB_NOT_FOUND')
      const child = this.child = spawn(await this.locate(), ['-P',String(this.privatePort),'server','nodaemon'],
        { windowsHide: true, stdio: 'ignore' })
      child.once('close', () => { if (this.child === child) this.child = null })
      child.on('error', () => {})
    }
    for (let i = 0; i < 30 && this.child; i++) {
      try { await checkLocalPort(this.privatePort); return ['-P',String(this.privatePort)] } catch { await delay(100) }
    }
    throw deviceError('独立 ADB 启动失败，请检查 MuMu 的 ADB 调试设置。', 'ADB_NOT_FOUND')
  }

  async command(args, timeout, input) {
    if (this.readOnly && args[0] === 'connect') return ''
    if (this.readOnly && args[0] !== 'devices' && !(args[2] === 'shell' && args[4].startsWith('settings get ')) &&
        !(args[2] === 'reverse' && args[3] === '--list')) throw deviceError('验收模式禁止修改设备。')
    this.selecting ||= this.selectServer().finally(() => { this.selecting = null })
    const prefix = await this.selecting
    return super.command([...prefix,...args], timeout, input)
  }
}

export class DesktopDevices extends DeviceService {
  constructor(filename, loadCatalog, adb = new DesktopAdb()) {
    super({ adb, store: new DeviceStore(filename), loadCatalog })
  }

  get active() { return Object.values(this.store.bindings).filter(isActive) }

  async initialize() {
    await this.store.initialize()
    // A previous process may have died after either of the two ADB writes.
    // Persist cleanup intent before polling. Never reconnect on a cold start.
    if (this.active.length) {
      for (const item of this.active) {
        item.enabled = false
        item.phase = 'disconnecting'
        delete item.nextPort
      }
      await this.store.save()
      await this.reconcile()
    }
  }

  async findDevice(id) {
    const device = await super.findDevice(id)
    if (!device.stable || device.ambiguous) throw deviceError('设备身份不唯一，请检查模拟器克隆或重新授权。')
    return device
  }

  async saveBinding(binding) {
    if (binding.phase === 'connecting' && !isClear(binding.previousProxy)) {
      throw deviceError('设备已使用外部代理，桌面版不会覆盖。请先在原应用断开。')
    }
    return super.saveBinding(binding)
  }

  async establish(device, binding) {
    if (!device.stable || device.ambiguous) throw deviceError('设备身份不唯一，已暂停接入。')
    if (binding.phase === 'connected' && await this.adb.getProxy(device.serial) !== this.managedProxy(binding)) {
      throw deviceError('设备代理已被更改，已暂停接入。')
    }
    return super.establish(device, binding)
  }

  async restore(device, binding) {
    if (!device.stable || device.ambiguous) throw deviceError('身份不唯一，等待恢复。')
    const target = reverseTarget(await this.adb.reverseList(device.serial), binding.devicePort)
    if (target && target !== 'tcp:' + binding.port &&
        await this.adb.getProxy(device.serial) === this.managedProxy(binding)) {
      throw deviceError('通道已被其他工具接管，保留设备设置，等待检查。')
    }
    return super.restore(device, binding)
  }

  async inspect() {
    return this.exclusive(async () => {
      const devices = await this.discover(true)
      const rows = []
      for (const device of devices) {
        const binding = this.store.bindings[device.id]
        const active = isActive(binding)
        let state = device.state
        let proxy = ''
        if (state === 'device') {
          if (device.ambiguous || !device.stable) state = 'ambiguous'
          else {
            try {
              const current = await this.adb.getProxy(device.serial)
              if (!isClear(current)) proxy = /^127\.0\.0\.1:\d+$/.test(current) ? current : '外部地址'
              state = proxy ? 'external' : 'available'
              if (active) {
                const target = reverseTarget(await this.adb.reverseList(device.serial), binding.devicePort)
                state = binding.phase === 'disconnecting' ? 'pending'
                  : current === this.managedProxy(binding) && target === 'tcp:' + binding.port ? 'connected' : 'conflict'
              }
            } catch { state = 'offline' }
          }
        }
        rows.push({ id: device.id, name: device.name || device.model, serial: device.serial,
          android: device.androidVersion, state, proxy, port: active ? binding.port : 0 })
      }
      for (const binding of this.active) {
        if (!rows.some(row => row.id === binding.deviceId)) {
          rows.push({ id: binding.deviceId, name: binding.name, port: binding.port,
            state: binding.enabled ? 'offline' : 'pending' })
        }
      }
      return rows
    })
  }

  async release() {
    // Disconnect, including offline devices. Leave a durable journal if cleanup fails.
    for (const item of this.active) await this.disconnect(item.deviceId).catch(() => {})
    return this.active.length
  }
}
