import test from 'node:test'
import assert from 'node:assert/strict'
import { once } from 'node:events'
import { BridgeClient } from '../server/devices/bridge.mjs'
import { createBridgeServer } from '../server/devices/bridgeServer.mjs'
import { deviceError } from '../server/devices/adb.mjs'
import { resolveConfig } from '../server/runtime/config.mjs'

const token = 'b'.repeat(64)

async function fixture(t) {
  const calls = []
  const adb = {
    discover: async () => [{ serial: 'emu', state: 'device' }],
    getProxy: async () => ':0',
    addReverse: async (...args) => { calls.push(args) },
    shell: async () => assert.fail('arbitrary shell must not run'),
  }
  const server = createBridgeServer(token, adb, async port => {
    if (port === 17901) throw deviceError('unreachable', 'DEVICE_POOL_UNREACHABLE', 502)
    calls.push(port)
  })
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  t.after(() => server.close())
  const url = `http://127.0.0.1:${server.address().port}/adb`
  return { client: new BridgeClient(token, url), calls, url }
}

test('only opted-in containers select the bridge', () => {
  const env = { NODE_ENV: 'production', PPM_ADB_BRIDGE_TOKEN: token }
  assert.equal(resolveConfig(env).adbBridgeToken, token)
  assert.equal(resolveConfig({ ...env, PPM_PORTABLE: '1' }).adbBridgeToken, undefined)
  assert.equal(resolveConfig({ NODE_ENV: 'production' }).adbBridgeToken, undefined)
  assert.throws(() => createBridgeServer(''))
})

test('bridge rejects unknown callers, devices, commands and out-of-range ports', async t => {
  const { client, calls, url } = await fixture(t)
  await assert.rejects(new BridgeClient('c'.repeat(64), url).discover(), { status: 403 })
  await assert.rejects(client.getProxy('emu'), { status: 400 })
  await client.discover()
  await assert.rejects(client.request('shell', 'emu', 'id'), { status: 400 })
  await assert.rejects(client.getProxy('unknown'), { status: 400 })
  await assert.rejects(client.checkPort(4173), { status: 400 })
  await assert.rejects(client.addReverse('emu', 27900, 5037), { status: 400 })
  await assert.rejects(client.addReverse('emu', 28000, 17900), { status: 400 })
  assert.deepEqual(calls, [])
})

test('bridge performs host port checks, forwards ADB calls and preserves errors', async t => {
  const { client, calls } = await fixture(t)
  await client.discover()
  assert.equal(await client.getProxy('emu'), ':0')
  await client.checkPort(17900)
  await client.addReverse('emu', 27900, 17900)
  assert.deepEqual(calls, [17900, ['emu', 27900, 17900]])
  await assert.rejects(client.checkPort(17901), { status: 502, code: 'DEVICE_POOL_UNREACHABLE' })
})
