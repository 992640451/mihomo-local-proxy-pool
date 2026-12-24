import { localSerial } from './emulators.mjs'
import { isIP } from 'node:net'
import { deviceError, reverseTarget } from './adb.mjs'

function parseEgress(raw) {
  const response = raw.replace(/\r+\n/g, '\n')
  const boundary = response.indexOf('\n\n')
  if (!/^HTTP\/1\.[01] 200\b/.test(response) || boundary < 0) return null
  const value = JSON.parse(response.slice(boundary + 2))
  if (!isIP(value.ip) || !/^[A-Z]{2}$/.test(value.country_code)) return null
  return { ip: value.ip, country: value.country_code }
}

async function readPath(adb, serial, localPort) {
  // Fixed destination on both paths. Do not return the public IP or raw HTTP body to the UI.
  const viaPool = localPort !== null
  const path = '/?fields=ip,country_code'
  const request = 'GET ' + (viaPool ? 'http://ipwho.is' : '') + path + ' HTTP/1.0\r\nHost: ipwho.is\r\nConnection: close\r\n\r\n'
  const peer = viaPool ? ['127.0.0.1', String(localPort)] : ['ipwho.is', '80']
  try {
    const raw = await adb.command(['-s',serial,'shell','-T','toybox','nc','-w','5','-W','9',...peer], 15500, request)
    return parseEgress(raw)
  } catch { return null }
}

// The shell is a special Android UID. Cross-check with a regular app outside the VPN test package.
export async function readAppPaths(adb, serial, full = false) {
  if (!localSerial(serial)) return null
  try {
    const installed = await adb.shell(serial,'pm list instrumentation org.localprobe.pathcheck')
    if (!installed.includes('org.localprobe.pathcheck/.PathCheck') &&
        !installed.includes('org.localprobe.pathcheck/org.localprobe.pathcheck.PathCheck')) return null
    const options = full ? '-e network full ' : ''
    const output = await adb.shell(serial, 'am instrument -w -r ' + options + 'org.localprobe.pathcheck/.PathCheck', full ? 30000 : 15000)
    if (!/^INSTRUMENTATION_CODE: -1\s*$/m.test(output)) return { status: 'unknown' }
    const https = /^INSTRUMENTATION_RESULT: ppm_https=([A-Z]{2})\r?$/m.exec(output)?.[1] ?? null
    const socket = /^INSTRUMENTATION_RESULT: ppm_socket=([A-Z]{2})\r?$/m.exec(output)?.[1] ?? null
    const vpn = /^INSTRUMENTATION_RESULT: ppm_vpn=(yes|no)\r?$/m.exec(output)?.[1] ?? 'unknown'
    const result = { https, socket, vpn, status: !https || !socket ? 'unknown' : https === socket ? 'same' : 'different' }
    if (full) {
      const lines = new Set(output.split(/\r?\n/))
      for (const name of ['dns','dns6','stun','udp4','udp6']) {
        result[name] = lines.has('INSTRUMENTATION_RESULT: ppm_' + name + '=ok') ? 'ok' : 'unknown'
      }
    }
    return result
  } catch { return { status: 'unknown' } }
}

async function mapping(adb, serial, port) {
  const proxy = await adb.getProxy(serial)
  const local = Number(/^127\.0\.0\.1:((?:17|27)9\d\d)$/.exec(proxy)?.[1])
  if (!local) return null
  return reverseTarget(await adb.reverseList(serial), local) === 'tcp:' + port ? local : null
}

export async function comparePaths(adb, serial, port) {
  const local = await mapping(adb, serial, port)
  if (!local) throw deviceError('所选池与设备当前的系统代理或 ADB 映射不匹配，请核对已接入的代理池。', 'DEVICE_POOL_MISMATCH', 409)
  const [plain, viaPool, app] = await Promise.all([
    readPath(adb,serial,null), readPath(adb,serial,local), readAppPaths(adb,serial)
  ])
  if (await mapping(adb,serial,port) !== local) throw deviceError('检测期间代理设置发生变化，请重新检测。', 'DEVICE_MAPPING_CHANGED', 409)
  return {
    checkedAt: new Date().toISOString(), port, app,
    ordinary: plain?.country ?? null, proxied: viaPool?.country ?? null,
    comparison: !plain || !viaPool ? 'unknown' : plain.ip === viaPool.ip ? 'same' : 'different'
  }
}

export async function diagnoseDevice(adb, serial, port, mode) {
  if (!Number.isInteger(port) || port < 17900 || port > 17999 || !['compare','lab'].includes(mode)) {
    throw deviceError('请选择有效的诊断类型和代理池。','INVALID_DIAGNOSTIC',400)
  }
  if (mode === 'compare') return comparePaths(adb,serial,port)
  if (!localSerial(serial)) throw deviceError('P1 仅支持本机模拟器实例。','LAB_UNSUPPORTED',400)
  if (!await mapping(adb, serial, port)) throw deviceError('请先确认设备已接入所选代理池。','DEVICE_POOL_MISMATCH',409)
  if (!(await adb.shell(serial,'pm path org.localprobe.ppmcompanion')).startsWith('package:')) {
    throw deviceError('请在模拟器安装 PPM Network Lab 测试包。','LAB_NOT_INSTALLED',409)
  }
  const { runLab } = await import('../../companion/runner.mjs').catch(() => {
    throw deviceError('电脑端缺少 P1 诊断模块，请检查桥接程序所在目录。','LAB_UNAVAILABLE',503)
  })
  let comparison
  try {
    const run = await runLab({
      adb, serial, port, rounds: 6, signal: AbortSignal.timeout(90000), consentMs: 40000,
      onFirstSample() {
        // Run both checks while the lab is active. A missing result must never imply full coverage.
        comparison = comparePaths(adb, serial, port).catch(() => ({
          checkedAt: new Date().toISOString(), port, ordinary: null, proxied: null, comparison: 'unknown'
        }))
      }
    })
    const { passed, summary, cleanup, durationMs, deviceHttps, deviceCountries } = run
    return { paths: await comparison, checkedAt:new Date().toISOString(), port, passed:passed && deviceHttps === '2/2',
      summary, cleanup, durationMs, deviceHttps, deviceCountries }
  } catch (error) {
    if (error.status) throw error
    throw deviceError('P1 自检未完成，请确认没有其他 VPN、已同意 Android 授权并保持测试应用在前台。','LAB_INCOMPLETE',409)
  }
}
