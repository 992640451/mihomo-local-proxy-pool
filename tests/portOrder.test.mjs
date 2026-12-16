import assert from 'node:assert/strict'
import { mkdtemp, rm, writeFile } from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'
import test from 'node:test'
import { AuditStore } from '../server/audit/store.mjs'
import { applyEmbeddedPort, embeddedListeners, ensureEmbeddedCore } from '../server/embeddedCore.mjs'
import { verifyProxyPool } from '../server/egressProbe.mjs'
import { connectionSummary, sortPorts } from '../src/domain.js'

test('port order is numeric and independent of recent changes and probe status', () => {
  const items = [
    { port: 17902, createdAt: 10, alias: '测试 10', listenerCheck: { detail: 'fail' } },
    { port: 17900, createdAt: 20, alias: '测试 2' },
    { port: 17903, alias: '测试 3' },
    { port: 17901, createdAt: 10, alias: '测试 1' },
  ]
  const sorted = order => sortPorts(items, order).map(v => v.port)
  assert.deepEqual(sorted(), [17900, 17901, 17902, 17903])
  assert.deepEqual(sorted('unknown'), sorted())
  assert.deepEqual(sorted('port-desc'), [17903, 17902, 17901, 17900])
  assert.deepEqual(sorted('newest'), [17900, 17901, 17902, 17903])
  assert.deepEqual(sorted('oldest'), [17901, 17902, 17900, 17903])
  assert.deepEqual(sorted('name'), [17901, 17900, 17903, 17902])
  assert.equal(items[0].port, 17902)
})

test('historical timestamps start after deletion and survive edits and restart', async t => {
  const dir = await mkdtemp(path.join(os.tmpdir(), 'ppm-order-'))
  const audit = new AuditStore()
  t.after(async () => { audit.close(); await rm(dir, { recursive: true, force: true }) })
  const start = Date.now() - 5000
  const record = (action, delta, outcome = 'success') => audit.record({
    targetType: 'port', targetId: '17902', action, outcome, createdAt: start + delta,
  })
  record('port.apply', 1)
  record('port.delete', 2)
  record('port.apply', 3, 'failure')
  record('port.apply', 4)
  record('port.apply', 5)
  record('port.delete', 6, 'failure')
  const opts = {
    statePath: path.join(dir, 'state.json'), configPath: path.join(dir, 'config.yaml'),
    controllerUrl: '', definitionProvider: () => [{ id: 'n', raw: { name: 'test', type: 'http', server: 'example.invalid', port: 80 } }],
  }
  await writeFile(opts.statePath, JSON.stringify({ version: 2, ports: { 17902: { nodeId: 'n' } } }))
  await ensureEmbeddedCore('', { ...opts, portCreationTimes: audit.portCreationTimes() })
  const edit = await applyEmbeddedPort({ ...opts, port: 17902, nodeId: 'n', enabled: false })
  assert.equal(edit.createdAt, start + 4)
  const added = await applyEmbeddedPort({ ...opts, port: 17900, nodeId: 'n' })
  assert.ok(added.createdAt > edit.createdAt)
  await ensureEmbeddedCore('', opts)
  const listeners = await embeddedListeners('', opts)
  assert.deepEqual(sortPorts(listeners, 'oldest').map(l => l.createdAt), [start + 4, added.createdAt])
})

test('failed egress summarizes resets and timeouts without leaking network details', async () => {
  const codes = ['ECONNRESET', 'ETIMEDOUT']
  const result = await verifyProxyPool({ port: 17902, attempts: 2, probe: async () => {
    throw new Error('fetch failed', { cause: { code: codes.shift(), message: 'sensitive' } })
  } })
  assert.equal(connectionSummary(result).detail, '本地端口已打开，出口连接被中断、出口请求超时（0/2 成功）。')
  assert.doesNotMatch(JSON.stringify(result), /sensitive/)
})
