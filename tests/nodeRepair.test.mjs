import assert from 'node:assert/strict'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'
import test from 'node:test'
import YAML from 'yaml'
import { applyEmbeddedPort, embeddedListeners, exportEmbeddedCoreState, repairEmbeddedPort } from '../server/embeddedCore.mjs'
import { createNodeRepairPlanner } from '../server/subscriptions/nodeRepair.mjs'

function node(id, name, active, providerId = 'a') {
  return { id, providerId, provider: '同名订阅', active, subscriptionEnabled: true,
    raw: { type: 'http', name, server: id + '.example', port: 8080, password: 'secret' } }
}

function preview(definitions, nodeIds) {
  const byId = new Map(definitions.map(item => [item.id, item]))
  return createNodeRepairPlanner(byId)({ nodeIds })
}

test('matches by subscription ID and exact name only, without exposing endpoints or credentials', () => {
  const definitions = [
    node('old', '日本 A', false), node('foreign', '日本 A', true, 'b'),
    node('renamed', '日本 a', true), node('similar', '日本 A 2', true),
  ]
  assert.equal(preview(definitions, ['old']).count, 0)
  definitions.push(node('new', '日本 A', true))
  const result = preview(definitions, ['old'])
  assert.equal(result.count, 1)
  assert.equal(result.entries[0].replacementId, 'new')
  assert.doesNotMatch(JSON.stringify(result), /example|secret/)
  assert.equal(preview(definitions, ['new']), null)
  assert.equal(preview(definitions, ['unknown']).count, 0)
})

test('skips disabled, ambiguous, already-used and many-to-one replacements', () => {
  const old = node('old', 'A', false), fresh = node('new', 'A', true)
  assert.equal(preview([old, { ...fresh, subscriptionEnabled: false }], ['old']).count, 0)
  assert.equal(preview([{ ...old, subscriptionEnabled: false }, fresh], ['old']).count, 0)
  assert.equal(preview([old, fresh, node('another', 'A', true)], ['old']).count, 0)
  assert.equal(preview([old, fresh], ['old', 'new']).count, 0)
  const collision = preview([old, fresh, node('older', 'A', false)], ['old', 'older'])
  assert.equal(collision.count, 0)
  assert.ok(collision.entries.every(entry => entry.reason && !entry.replacementId))
})

async function fixture(t) {
  const root = await mkdtemp(path.join(os.tmpdir(), 'ppm-repair-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const definitions = [node('old', 'A', false), node('keep', 'B', true), node('new', 'A', true),
    node('lost', 'C', false), node('other', 'C', true, 'b')]
  const options = {
    statePath: path.join(root, 'state.json'), configPath: path.join(root, 'config.yaml'),
    definitionProvider: () => definitions, controllerUrl: '',
  }
  await applyEmbeddedPort({ ...options, port: 17900, nodeIds: ['old', 'keep', 'lost'],
    strategy: 'fallback', strategyOptions: { intervalSeconds: 91 }, protocol: 'HTTP' })
  await applyEmbeddedPort({ ...options, port: 17901, nodeIds: ['old'], protocol: 'Mixed', enabled: false })
  const [first, second] = await embeddedListeners(root, options)
  const initial = await exportEmbeddedCoreState(options)
  return { root, definitions, options, first, second, initial }
}

test('repairs only unique slots, preserving the primary, order, other ports and disabled state', async t => {
  const { root, options, first, second, initial } = await fixture(t)
  const result = await repairEmbeddedPort(root, first.port, first.nodeRepair.revision, options)
  assert.equal(result.repaired, 1)
  assert.equal(result.remaining, 1)
  const updated = await exportEmbeddedCoreState(options)
  assert.deepEqual(updated.ports[17900], { ...initial.ports[17900], nodeIds: ['new', 'keep', 'lost'], nodeId: 'new' })
  assert.deepEqual(updated.ports[17901], initial.ports[17901])
  const config = YAML.parse(await readFile(options.configPath, 'utf8'))
  assert.deepEqual(config['proxy-groups'][0].proxies, ['ppm-node-new', 'ppm-node-keep', 'ppm-node-lost'])
  assert.equal((await embeddedListeners(root, options))[0].nodeRepair.count, 0)
  await repairEmbeddedPort(root, second.port, second.nodeRepair.revision, options)
  assert.deepEqual((await exportEmbeddedCoreState(options)).ports[17901], {
    ...initial.ports[17901], nodeIds: ['new'], nodeId: 'new',
  })
})

test('rejects stale confirmation, active sessions, and replay without changing the port', async t => {
  const { root, definitions, options, first, initial } = await fixture(t)
  const repair = () => repairEmbeddedPort(root, first.port, first.nodeRepair.revision, options)
  definitions[2].id = 'changed'
  await assert.rejects(repair, { code: 'NODE_REPAIR_STALE' })
  definitions[2].id = 'new'
  options.proxySessionStore = { assertIdle() { throw new Error('busy session') } }
  await assert.rejects(repair, /busy session/)
  assert.deepEqual(await exportEmbeddedCoreState(options), initial)
  delete options.proxySessionStore
  const attempts = await Promise.allSettled([repair(), repair()])
  assert.equal(attempts[0].status, 'fulfilled')
  assert.equal(attempts[1].reason.code, 'NODE_REPAIR_STALE')
})

test('a rejected core reload rolls back both files and reloads the old configuration', async t => {
  const { root, options, first, initial } = await fixture(t)
  const before = await readFile(options.configPath, 'utf8')
  options.controllerUrl = 'http://controller.invalid'
  const reload = t.mock.method(globalThis, 'fetch', async () => new Response('{}'))
  reload.mock.mockImplementationOnce(async () => new Response('failed', { status: 500 }))
  await assert.rejects(repairEmbeddedPort(root, first.port, first.nodeRepair.revision, options), /重载失败/)
  assert.equal(reload.mock.callCount(), 2)
  assert.deepEqual(await exportEmbeddedCoreState(options), initial)
  assert.equal(await readFile(options.configPath, 'utf8'), before)
})
