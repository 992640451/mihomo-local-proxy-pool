import { localSerial } from './emulators.mjs'
import { access } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import { deviceError } from './adb.mjs'

// Only these host-side build outputs may be installed. No paths or install flags
// are accepted from the browser or the Docker bridge.
export const vpnPackage = 'org.localprobe.ppmcompanion'
const vpn = {
  name: 'PPM Network Lab', id: vpnPackage, apk: 'ppm-lab.apk', build: 'companion/build.ps1',
  minimum: 2, check: 'cmd package resolve-activity --brief -n ' + vpnPackage + '/.TunnelControl',
  component: 'TunnelControl',
}
const probe = {
  name: 'PPM Path Check', id: 'org.localprobe.pathcheck', apk: 'ppm-path-check.apk',
  build: 'companion/build.ps1 -PathCheck', minimum: 1,
  check: 'pm list instrumentation org.localprobe.pathcheck', component: 'PathCheck',
}

function installedVersion(packages, app) {
  const entry = packages.split(/\r?\n/).find(line => line.split(/\s+/)[0] === 'package:' + app.id)
  if (!entry) return null
  const version = /\bversionCode:(\d+)\b/.exec(entry)
  // An unknown version may be newer. Check its actual entry point instead of replacing it.
  return version ? Number(version[1]) : Infinity
}

async function hasComponent(adb, serial, app) {
  const output = await adb.shell(serial, app.check)
  const tokens = output.split(/\s+/).map(token => token.replace(/^instrumentation:/, ''))
  return tokens.includes(app.id + '/.' + app.component) || tokens.includes(app.id + '/' + app.id + '.' + app.component)
}

export async function requireVpnApp(adb, serial) {
  if (!await hasComponent(adb, serial, vpn)) {
    throw deviceError('PPM Network Lab 未就绪，请先断开整机模式，再点击「一键接入」检查安装。', 'TUN_APK_MISSING')
  }
}

async function ensureApp(adb, serial, packages, app, checkFile) {
  const version = installedVersion(packages, app)
  const needsInstall = version === null || version < app.minimum
  if (needsInstall) {
    const path = fileURLToPath(new URL('../../.local/companion/' + app.apk, import.meta.url))
    try { await checkFile(path) } catch {
      throw deviceError(`电脑端缺少 ${app.apk}，请在桥接电脑上运行 ${app.build} 后重试。`, 'TUN_APK_FILE_MISSING', 503)
    }
    try {
      const args = ['-s', serial, 'install']
      if (version !== null) args.push('-r')
      const output = await adb.command([...args, path], 45000)
      if (!/^Success\b/m.test(output)) throw new Error('Installation not confirmed')
    } catch {
      throw deviceError(`${app.name} 安装失败，请检查模拟器的安装提示、ADB 授权、剩余空间及原应用签名。不会自动卸载已有应用。`, 'TUN_INSTALL_FAILED', 502)
    }
  }
  if (!await hasComponent(adb, serial, app)) {
    throw deviceError(`${app.name} 的入口不可用，请确认应用已启用且版本正确。`, 'TUN_APK_INVALID')
  }
  return needsInstall
}

// Called only on explicit TUN connection. Reconciliation must not reinstall
// software the user removed, and a diagnostic failure cannot block the VPN.
export async function ensureCompanionApps(adb, serial, checkFile = access) {
  if (!localSerial(serial)) throw deviceError('自动安装仅支持本机模拟器。', 'TUN_DEVICE_UNSUPPORTED')
  const packages = await adb.shell(serial, 'pm list packages --user current --show-versioncode org.localprobe')
  if (packages.trim() && !packages.split(/\r?\n/).every(line => line.startsWith('package:'))) {
    throw deviceError('无法读取模拟器应用列表，请检查 ADB 授权后重试。', 'TUN_APP_QUERY_FAILED')
  }
  const installed = []
  if (await ensureApp(adb, serial, packages, vpn, checkFile)) installed.push(vpn.name)
  try {
    if (await ensureApp(adb, serial, packages, probe, checkFile)) installed.push(probe.name)
  } catch (error) {
    return { installed, warning: error.code?.startsWith('TUN_') ? error.message : '无法检查 PPM Path Check，请确认设备连接。' }
  }
  return { installed }
}
