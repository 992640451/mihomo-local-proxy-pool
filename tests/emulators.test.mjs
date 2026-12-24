import test from 'node:test'
import assert from 'node:assert/strict'
import { AdbClient } from '../server/devices/adb.mjs'
import { blueStacks, deviceHash, genymotion, rejectConflicts } from '../server/devices/emulators.mjs'
import { validTunnelRequest } from '../server/devices/tunnel.mjs'

const uuid = '12345678-1234-1234-1234-123456789012'
const geny = port => ({ name: 'Phone', uuid, state: 'on', adb_serial: '127.0.0.1:' + port, adb_serial_port: port })
const parse = (...instances) => genymotion({ exit_code: 0, instances }, () => true)
const config = [
  'bst.enable_adb_access="1"',
  'bst.instance.Pie64.display_name="Test"',
  'bst.instance.Pie64.android_id="abcdef123456"',
  'bst.instance.Pie64.adb_port="5655"',
  'bst.instance.Pie64.status.adb_port="5555"',
].join('\r\n')

function client(devices, serial, identity = 'abcdef123456', version = '13') {
  const adb = new AdbClient({ platform: 'win32', inventory: async () => ({ devices: structuredClone(devices) }) })
  adb.locate = async () => 'adb'
  adb.command = async args => {
    assert.deepEqual(args, ['devices', '-l'])
    return serial + ' device model:Android'
  }
  adb.shell = async () => [identity, uuid, version].join('\n')
  return adb
}

test('Genymotion identity survives port changes, rejects nonlocal and duplicated endpoints', async () => {
  assert.equal(parse(geny(5555))[0].id, parse(geny(6666))[0].id)
  assert.equal(parse({ ...geny(5555), adb_serial: '192.168.1.1:5555' })[0].state, 'unverified')
  assert.equal(genymotion({ exit_code: 0, instances: [geny(5555)] }, () => false)[0].state, 'unverified')
  const conflict = rejectConflicts(parse(geny(5555), { ...geny(5555), uuid: uuid.replace('1','2') }))
  assert.ok(conflict.every(d => d.state === 'ambiguous'))
  const rows = await client(parse(geny(5555)), '127.0.0.1:5555').discover()
  assert.equal(rows[0].canTunnel, true)
  assert.equal(rows[0].id, parse(geny(5555))[0].id)
})

test('BlueStacks checks live port, alias, identity and Android major before TUN', async () => {
  const devices = blueStacks(config, port => port === 5555)
  const serial = 'emulator-5554'
  const [row] = await client(devices, serial).discover()
  assert.equal(row.id, deviceHash('android:abcdef123456'))
  assert.equal(row.canTunnel, true)
  assert.equal(row.serial, serial)
  assert.ok(validTunnelRequest(serial, 17900, 'a'.repeat(64), 'start'))
  assert.equal((await client(devices, serial, 'abcdef123456', '9').discover())[0].canTunnel, false)
  assert.equal((await client(devices, serial, 'def123456').discover())[0].state, 'ambiguous')
  assert.equal(blueStacks(config.replace('="1"', '="0"'), () => true)[0].state, 'adbDisabled')
  assert.equal(blueStacks(config, () => false)[0].state, 'offline')
  assert.ok(rejectConflicts([...devices, ...blueStacks(config, () => true)]).every(d => d.state === 'ambiguous'))
})

test('unverified loopback and generic emulator transports cannot authorize app installation', async () => {
  for (const serial of ['127.0.0.1:5555', 'emulator-5554']) {
    const adb = client([], serial)
    assert.equal((await adb.discover())[0].canTunnel, false)
    await assert.rejects(adb.tunnel(serial, 17900, 'a'.repeat(64), 'prepare'), { code: 'TUN_DEVICE_UNSUPPORTED' })
  }
})
