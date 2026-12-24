import { localSerial } from './emulators.mjs'
import { spawn } from 'node:child_process'
import { access } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import { setTimeout as delay } from 'node:timers/promises'
import { deviceError } from './adb.mjs'
import { readAppPaths } from './diagnostics.mjs'
import { ensureCompanionApps, requireVpnApp, vpnPackage as packageName } from './companionApps.mjs'

const executable = fileURLToPath(new URL('../../.local/companion/ppm-gateway.exe', import.meta.url))
const workers = new Map()

export function validTunnelRequest(serial, port, key, action) {
  return localSerial(serial) && Number.isInteger(port) && port >= 17900 && port <= 17999 &&
    typeof key === 'string' && /^[a-f0-9]{64}$/.test(key) && ['prepare', 'start', 'stop', 'verify'].includes(action)
}

async function startWorker(forward, port, key) {
  const child = spawn(executable, [], { windowsHide: true, stdio: ['pipe', 'pipe', 'ignore'] })
  const ready = await new Promise(resolve => {
    const timer = setTimeout(() => finish(false), 6500)
    function finish(ok) { clearTimeout(timer); resolve(ok) }
    child.once('error', () => finish(false))
    child.once('exit', () => finish(false))
    child.stdin.on('error', () => finish(false))
    child.stdout.once('data', chunk => finish(chunk.toString().trim() === 'ready'))
    child.stdin.write(`${forward} ${port} ${key}\n`)
  })
  if (!ready) {
    child.kill()
    throw deviceError('整机通道握手失败，请检查配套应用与电脑端版本。', 'TUN_HANDSHAKE_FAILED', 502)
  }
  return child
}

// Only remove a forward whose device, allocated port and abstract socket match.
// After an ADB/bridge restart the session can reclaim its own forward.
async function forwards(adb, serial, target) {
  return (await adb.command(['forward', '--list'])).split(/\r?\n/).flatMap(line => {
    const [owner, local, remote] = line.trim().split(/\s+/)
    return owner === serial && remote === target && /^tcp:\d+$/.test(local) ? [local] : []
  })
}

async function removeForwards(adb, serial, target) {
  for (const local of await forwards(adb, serial, target)) {
    await adb.command(['-s', serial, 'forward', '--remove', local])
  }
}

async function currentSession(adb, serial) {
  const dump = await adb.shell(serial, 'dumpsys activity service ' + packageName + '/.PoolVpn')
  return /PPM_TUN=([0-9a-f]{16})/.exec(dump)?.[1]
}

async function requireIdleVpn(adb, serial) {
  const dump = await adb.shell(serial, 'dumpsys vpn_management')
  const types = [...dump.matchAll(/Active vpn type:\s*(-?\d+)\b/g)]
  if (!types.length || types.some(match => match[1] !== '-1')) {
    throw deviceError('检测到其他 VPN 或无法判断状态，请先在模拟器断开其他 VPN。', 'TUN_CONFLICT')
  }
}

async function launchVpn(adb, serial, key) {
  await requireVpnApp(adb, serial)
  await requireIdleVpn(adb, serial)
  await adb.shell(serial, 'am start -n ' + packageName + '/.TunnelControl --es key ' + key)
  const deadline = Date.now() + 60000
  while (Date.now() < deadline) {
    await delay(400)
    if (await currentSession(adb, serial) === key.slice(0,16)) return
  }
  throw deviceError('整机代理未启动，请在模拟器中允许 VPN 连接后重试。', 'TUN_PERMISSION')
}

export async function manageTunnel(adb, serial, port, key, action) {
  if (!validTunnelRequest(serial, port, key, action)) throw deviceError('整机代理需要本机模拟器和有效的 Mixed 端口。', 'INVALID_TUN', 400)
  const id = key.slice(0, 16)
  const target = 'localabstract:ppm.tun.' + id
  const worker = workers.get(key)
  const session = await currentSession(adb, serial)
  if (action === 'stop') {
    if (worker) worker.kill()
    await removeForwards(adb, serial, target)
    if (session === id || (!session && (await adb.shell(serial, 'dumpsys activity activities | grep TunnelControl || true')).includes('.TunnelControl'))) {
      await adb.shell(serial, 'am start -n ' + packageName + '/.TunnelControl --es key ' + key + ' --ez stop true')
      for (let i = 0; i < 20; i++) {
        await delay(200)
        if (await currentSession(adb, serial) !== id) return
      }
      throw deviceError('整机 VPN 尚未关闭，请重试清理。', 'TUN_REMAINS')
    }
    return
  }
  if (action === 'verify') {
    let app = session === id && worker && await readAppPaths(adb, serial, true)
    // A just-reconnected link may still have failed requests in flight.
    if (app?.vpn === 'yes' && (!app.socket || !app.https) && workers.get(key) === worker) {
      app = await readAppPaths(adb, serial, true)
    }
    if (app?.vpn !== 'yes' || !app.socket || !app.https || workers.get(key) !== worker || await currentSession(adb,serial) !== id) {
      throw deviceError('无法确认整机出口，请检查 PPM Path Check、代理池和 VPN 状态。', 'TUN_VERIFY_FAILED', 502)
    }
    return { ...app, checkedAt: new Date().toISOString() }
  }
  if (action === 'prepare') {
    if (session) throw deviceError('请先断开已有整机代理，再接入新设备。', 'TUN_CONFLICT')
    await requireIdleVpn(adb, serial)
    await requireGateway()
    return ensureCompanionApps(adb, serial)
  }
  if (session === id && worker && worker.exitCode === null && !worker.killed &&
      (await forwards(adb, serial, target)).includes('tcp:' + worker.forward)) return
  await requireGateway()
  if (session && session !== id) throw deviceError('已有其他整机代理正在运行。', 'TUN_CONFLICT')
  if (!session) await launchVpn(adb, serial, key)
  if (worker) worker.kill()
  await removeForwards(adb, serial, target)
  const forward = await adb.command(['-s', serial, 'forward', '--no-rebind', 'tcp:0', target])
  if (!/^\d+$/.test(forward)) throw deviceError('未能分配整机通道。', 'TUN_FORWARD_FAILED', 502)
  try {
    const child = await startWorker(forward, port, key)
    child.forward = forward
    workers.set(key, child)
    child.once('exit', () => { if (workers.get(key) === child) workers.delete(key) })
  } catch (error) {
    await removeForwards(adb, serial, target)
    throw error
  }
}

async function requireGateway() {
  await access(executable).catch(() => {
    throw deviceError('电脑端缺少转发程序，请运行 companion/build.ps1 -Gateway。', 'TUN_GATEWAY_MISSING', 503)
  })
}
