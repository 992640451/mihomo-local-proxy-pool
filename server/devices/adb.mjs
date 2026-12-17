import { execFile } from 'node:child_process'
import { promisify } from 'node:util'
import { access } from 'node:fs/promises'
import { createHash } from 'node:crypto'
import path from 'node:path'

const execute = promisify(execFile)
export function deviceError(message, code = 'DEVICE_CONNECTION_FAILED', status = 409) {
  return Object.assign(new Error(message), { code, status })
}

export async function runFile(file, args, timeout = 10000, input) {
  try {
    const options = { encoding: 'utf8', windowsHide: true, timeout, maxBuffer: 256 * 1024 }
    if (input === undefined) return (await execute(file, args, options)).stdout.trim()
    return await new Promise((resolve, reject) => {
      const child = execFile(file, args, options, (error, stdout) => error ? reject(error) : resolve(stdout.trim()))
      child.stdin.on('error', () => {})
      // Keep stdin open until the HTTP peer closes: some Android netcats discard
      // their response when a pipe reaches EOF immediately after the request.
      child.stdin.write(input)
    })
  } catch {
    throw deviceError('设备命令未完成，请检查模拟器是否启动、ADB 是否已授权，然后重试。', 'ADB_COMMAND_FAILED', 502)
  }
}

export function parseDevices(output) {
  return output.split(/\r?\n/).flatMap(line => {
    const match = /^(\S+)\s+(device|offline|unauthorized)\b(.*)$/.exec(line.trim())
    if (!match) return []
    return [{ serial: match[1], state: match[2], model: /\bmodel:(\S+)/.exec(match[3])?.[1]?.replaceAll('_', ' ') || 'Android 设备' }]
  })
}

export function reverseTarget(output, port) {
  return output.split(/\r?\n/).map(line => line.trim().split(/\s+/)).find(parts => parts.at(-2) === `tcp:${port}`)?.at(-1) || null
}

async function exists(file) {
  try { await access(file); return true } catch { return false }
}

export class AdbClient {
  constructor({ run = runFile, env = process.env, platform = process.platform } = {}) {
    Object.assign(this, { run, env, platform })
    this.executable = null
    this.manager = null
    this.discoveredAt = 0
  }

  async locate() {
    if (this.executable && Date.now() - this.discoveredAt < 30000) return this.executable
    const executableName = this.platform === 'win32' ? 'adb.exe' : 'adb'
    const candidates = []
    if (this.env.PPM_ADB_PATH) {
      if (!await exists(this.env.PPM_ADB_PATH)) throw deviceError('指定的 PPM_ADB_PATH 不存在，请修正或移除该覆盖配置。', 'ADB_NOT_FOUND', 503)
      this.executable = this.env.PPM_ADB_PATH
      const manager = path.join(path.dirname(this.executable), 'MuMuManager.exe')
      this.manager = this.platform === 'win32' && await exists(manager) ? manager : null
      this.discoveredAt = Date.now()
      return this.executable
    }
    if (this.platform === 'win32') {
      // Query the running installation rather than persisting this computer's paths.
      const script = "[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false); Get-CimInstance Win32_Process -Filter \"Name='MuMuNxMain.exe' OR Name='MuMuPlayer.exe' OR Name='MuMuManager.exe' OR Name='adb.exe'\" | ForEach-Object { $_.ExecutablePath }"
      try {
        const processes = await this.run('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', script])
        for (const file of processes.split(/\r?\n/).filter(Boolean)) candidates.push(path.join(path.dirname(file), executableName))
      } catch {}
    }
    for (const directory of (this.env.PATH || this.env.Path || '').split(path.delimiter).filter(Boolean)) candidates.push(path.join(directory.replaceAll('"', ''), executableName))
    for (const sdk of [this.env.ANDROID_HOME, this.env.ANDROID_SDK_ROOT, this.env.LOCALAPPDATA && path.join(this.env.LOCALAPPDATA, 'Android', 'Sdk')].filter(Boolean)) candidates.push(path.join(sdk, 'platform-tools', executableName))
    this.executable = null
    this.manager = null
    for (const candidate of [...new Set(candidates)]) {
      if (!await exists(candidate)) continue
      if (!this.executable) this.executable = candidate
      const manager = path.join(path.dirname(candidate), 'MuMuManager.exe')
      if (this.platform === 'win32' && await exists(manager)) { this.executable = candidate; this.manager = manager; break }
    }
    this.discoveredAt = Date.now()
    if (!this.executable) throw deviceError('未找到 ADB。请先启动 MuMu，再点击“刷新设备”；其他 Android 设备可通过 Android SDK 的 ADB 接入。', 'ADB_NOT_FOUND', 503)
    return this.executable
  }

  async command(args, timeout, input) { return this.run(await this.locate(), args, timeout, input) }
  async shell(serial, command, timeout) { return this.command(['-s', serial, 'shell', '-T', command], timeout) }

  async discover() {
    await this.locate()
    let instances = []
    if (this.manager) {
      try {
        instances = Object.values(JSON.parse(await this.run(this.manager, ['info', '-v', 'all'])))
          .filter(item => item.is_android_started && item.adb_port && ['127.0.0.1', 'localhost'].includes(item.adb_host_ip))
        await Promise.all(instances.map(item => this.command(['connect', `127.0.0.1:${Number(item.adb_port)}`]).catch(() => {})))
      } catch {}
    }
    const rows = parseDevices(await this.command(['devices', '-l']))
    const inspected = await Promise.all(rows.map(async row => {
      if (row.state !== 'device') return { ...row, id: `unavailable:${row.serial}`, aliases: [row.serial] }
      try {
        const result = await this.shell(row.serial, 'settings get secure android_id; cat /proc/sys/kernel/random/boot_id; getprop ro.build.version.release')
        const [androidId, bootId, androidVersion] = result.split(/\r?\n/).map(value => value.trim())
        if (!bootId || !/^[0-9a-f-]{36}$/i.test(bootId)) throw new Error('missing identity')
        const stable = androidId && androidId !== 'null'
        const id = createHash('sha256').update(stable ? `android:${androidId}` : `boot:${bootId}`).digest('hex').slice(0, 24)
        const instance = instances.find(item => row.serial === `127.0.0.1:${item.adb_port}`)
        return { ...row, id, bootId, stable: Boolean(stable), androidVersion, name: instance?.name || row.model, aliases: [row.serial] }
      } catch { return { ...row, id: `unavailable:${row.serial}`, state: 'offline', aliases: [row.serial] } }
    }))
    const byBoot = new Map()
    for (const item of inspected) {
      const key = item.bootId || item.serial
      const existing = byBoot.get(key)
      if (existing) { existing.aliases.push(item.serial); continue }
      byBoot.set(key, item)
    }
    const devices = [...byBoot.values()]
    // Cloned Android IDs are ambiguous across reboots. Require a fresh selection.
    for (const item of devices) {
      if (devices.filter(other => other.id === item.id).length > 1) item.ambiguous = true
    }
    for (const item of devices) if (item.ambiguous) { item.id = createHash('sha256').update(`${item.id}:${item.bootId}`).digest('hex').slice(0, 24); item.stable = false }
    return devices
  }

  getProxy(serial) { return this.shell(serial, 'settings get global http_proxy') }
  async tunnel(serial, port, key, action) {
    const { manageTunnel } = await import('./tunnel.mjs')
    return manageTunnel(this, serial, port, key, action)
  }
  async diagnose(serial, port, mode) {
    const { diagnoseDevice } = await import('./diagnostics.mjs')
    return diagnoseDevice(this, serial, port, mode)
  }
  setProxy(serial, value) {
    // Signal "no proxy" to Android before removing the legacy settings key.
    if (value === 'null') return this.shell(serial, 'settings put global http_proxy :0 && settings delete global http_proxy')
    if (typeof value !== 'string' || value.length > 512 || /[\r\n\0]/.test(value)) throw deviceError('原代理配置无法安全恢复，请在 Android 设置中手动处理。', 'INVALID_DEVICE_PROXY')
    const quoted = "'" + value.replaceAll("'", "'\\''") + "'"
    return this.shell(serial, `settings put global http_proxy ${quoted}`)
  }
  reverseList(serial) { return this.command(['-s', serial, 'reverse', '--list']) }
  addReverse(serial, devicePort, hostPort) { return this.command(['-s', serial, 'reverse', '--no-rebind', `tcp:${devicePort}`, `tcp:${hostPort}`]) }
  removeReverse(serial, devicePort) { return this.command(['-s', serial, 'reverse', '--remove', `tcp:${devicePort}`]) }
  probe(serial, devicePort) {
    const request = 'GET http://ipwho.is/ HTTP/1.0\r\nHost: ipwho.is\r\nConnection: close\r\n\r\n'
    return this.command(['-s', serial, 'shell', '-T', 'toybox', 'nc', '-w', '5', '-W', '12', '127.0.0.1', String(Number(devicePort))], 18000, request)
  }
}
