import assert from 'node:assert/strict'
import path from 'node:path'
import test from 'node:test'
import { ensureCompanionApps, requireVpnApp } from '../server/devices/companionApps.mjs'
import { manageTunnel } from '../server/devices/tunnel.mjs'

const serial = '127.0.0.1:16384'
const vpn = 'org.localprobe.ppmcompanion'
const probe = 'org.localprobe.pathcheck'

function fixture({ mainVersion, probeVersion } = {}) {
  const calls = []
  const packages = new Map([[vpn, mainVersion], [probe, probeVersion]])
  const adb = {
    async shell(id, command) {
      assert.equal(id, serial)
      if (command.startsWith('pm list packages')) {
        return [...packages].filter(([, v]) => v).map(([name,v]) => 'package:' + name + ' versionCode:' + v).join('\r\n')
      }
      if (command.startsWith('cmd package resolve-activity')) return packages.get(vpn) >= 2 ? vpn + '/.TunnelControl' : 'No activity found'
      if (command.startsWith('pm list instrumentation')) return packages.get(probe) ? 'instrumentation:' + probe + '/.PathCheck (target=' + probe + ')' : ''
      throw Error('unexpected query')
    },
    async command(args, timeout) {
      const file = path.basename(args.at(-1))
      calls.push([...args.slice(0,-1), file, timeout])
      if (file === 'ppm-lab.apk') packages.set(vpn,2)
      if (file === 'ppm-path-check.apk') packages.set(probe,1)
      return 'Performing Streamed Install\r\nSuccess'
    },
  }
  const run = (check = async () => {}) => ensureCompanionApps(adb, serial, check)
  return { adb, calls, run, packages }
}

test('new MuMu installs the fixed pair once and verifies both Android entry points', async () => {
  const { run, calls, packages } = fixture()
  packages.set(vpn + '.other', 5)
  assert.deepEqual(await run(), { installed: ['PPM Network Lab', 'PPM Path Check'] })
  assert.deepEqual(await run(() => assert.fail('no APK required')), { installed: [] })
  assert.deepEqual(calls, [
    ['-s',serial,'install','ppm-lab.apk',45000],
    ['-s',serial,'install','ppm-path-check.apk',45000],
  ])
})

test('only legacy VPN versions are updated in place, newer versions are preserved', async () => {
  const { run, calls, packages } = fixture({ mainVersion:1, probeVersion:1 })
  assert.deepEqual(await run(), { installed: ['PPM Network Lab'] })
  packages.set(vpn, 7)
  assert.deepEqual(await run(), { installed: [] })
  assert.deepEqual(calls, [['-s',serial,'install','-r','ppm-lab.apk',45000]])
})

test('missing host APK, refused install and missing entry point fail safely', async () => {
  const { adb, run, calls } = fixture()
  const missing = async () => { throw Error('file missing') }
  await assert.rejects(run(missing), { code: 'TUN_APK_FILE_MISSING' })
  assert.equal(calls.length,0)
  adb.command = async () => 'Failure [INSTALL_FAILED_UPDATE_INCOMPATIBLE]'
  await assert.rejects(run(), { code: 'TUN_INSTALL_FAILED' })
  adb.command = async () => 'Success'
  await assert.rejects(run(), { code: 'TUN_APK_INVALID' })
  await assert.rejects(requireVpnApp(adb,serial), { code: 'TUN_APK_MISSING' })
})

test('optional probe failure does not block a usable VPN or expose raw device output', async () => {
  const { adb, run } = fixture({ mainVersion:2 })
  adb.command = async () => { throw Error('private device output') }
  const result = await run()
  assert.match(result.warning, /PPM Path Check/)
  assert.doesNotMatch(result.warning, /private device output/)
  assert.deepEqual(result.installed, [])
})

test('never install on USB devices, query errors or over an existing VPN', async () => {
  const { adb, run, calls } = fixture()
  await assert.rejects(ensureCompanionApps(adb,'usb'), { code:'TUN_DEVICE_UNSUPPORTED' })
  adb.shell = async () => 'Error: service unavailable'
  await assert.rejects(run(), { code:'TUN_APP_QUERY_FAILED' })
  adb.shell = async (_, command) => command.includes('vpn_management') ? 'Active vpn type: 1' : ''
  await assert.rejects(manageTunnel(adb,serial,17903,'a'.repeat(64),'prepare'), { code:'TUN_CONFLICT' })
  assert.equal(calls.length,0)
})
