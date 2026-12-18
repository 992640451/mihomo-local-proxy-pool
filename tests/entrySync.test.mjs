import test from 'node:test'
import assert from 'node:assert/strict'
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { DatabaseSync } from 'node:sqlite'
import { createMutationGate } from '../server/recovery/mutationGate.mjs'
import { EntrySync } from '../server/subscriptions/entrySync.mjs'
import { entryAccount, entryQuery, readClientSelection, localEntrySource, isEntryAddress } from '../server/subscriptions/entrySource.mjs'
import { clashAddress } from '../server/subscriptions/ziyoumao.mjs'
import { applyEmbeddedSubscriptionChange, ensureEmbeddedCore } from '../server/embeddedCore.mjs'

const url = 'https://frontsubapi.miaowuppaa.com/api/v1/client/subscribe?token=test-only'
const host = 'test.freecatnodles.com'
const raw = { type: 'trojan', name: 'test', server: host, sni: 'example.com', port: 41001 }
const old = '1.2.3.4'
const candidate = '2.3.4.5'
const account = entryAccount(url)
const query = entryQuery(account, raw)
const selection = { account, names: [query.name] }

async function fixture(t) {
  const directory = await mkdtemp(path.join(tmpdir(), 'ppm-entry-test-'))
  t.after(() => rm(directory, { recursive: true, force: true }))
  await writeFile(path.join(directory, 'ziyoumao-hosts.json'), JSON.stringify({ [host]: old }))
  const sub = { id: 's', url, enabled: true, activeSnapshotId: 'current' }
  const nodes = [{ id: 'one', providerId: 's', raw }]
  const state = { sub, nodes, directory, reloads: 0, probes: 0, seen: candidate, live: false, now: 1_000_000 }
  const options = {
    directory, gate: createMutationGate(), clock: () => state.now,
    store: { list: () => [sub], definitions: () => nodes },
    source: { selection: async () => selection, address: async () => state.seen },
    activeNodes: async () => new Set(['one']),
    checkLive: async () => state.live || state.reloads > 0,
    probe: async () => { state.probes++; return true },
    commit: change => change(async () => { state.reloads++ }),
  }
  const sync = new EntrySync(options)
  await sync.initialize()
  const applied = () => {
    const proxies = new Map(nodes.map(n => ['ppm-node-' + n.id, { ...n.raw }]))
    sync.apply(nodes, proxies)
    return [...proxies.values()].map(p => p.server)
  }
  return { sync, state, options, applied }
}

test('client profile selection is read-only, opaque and rejects ambiguity across profiles', async t => {
  const { state } = await fixture(t)
  const file = path.join(state.directory, 'database.sqlite')
  const db = new DatabaseSync(file)
  db.exec('CREATE TABLE profiles(url TEXT, selected_map TEXT)')
  const add = db.prepare('INSERT INTO profiles VALUES(?,?)')
  add.run(url + '&flag=clash', JSON.stringify({ group: raw.name }))
  assert.deepEqual(readClientSelection(file), selection)
  add.run(url + '-different', JSON.stringify({ group: raw.name }))
  assert.equal(readClientSelection(file), null)
  db.close()
  assert.equal(entryAccount(url + '&token=other'), null)
  assert.equal(entryAccount(url.replace('frontsubapi', 'fake')), null)
})

test('rotating client IPs match the same account without authorizing new subscription endpoints', async t => {
  const directory = await mkdtemp(path.join(tmpdir(), 'ppm-profile-test-'))
  const file = path.join(directory, 'database.sqlite')
  const db = new DatabaseSync(file)
  t.after(async () => {
    db.close()
    await rm(directory, { recursive: true, force: true })
  })
  db.exec('CREATE TABLE profiles(url TEXT, selected_map TEXT)')
  const alias = url.replace(new URL(url).hostname, candidate)
  db.prepare('INSERT INTO profiles VALUES(?,?)').run(alias, JSON.stringify({ group: raw.name }))
  const change = db.prepare('UPDATE profiles SET url=?')
  const select = () => readClientSelection(file)
  assert.deepEqual(select(), selection)
  assert.equal(entryAccount(alias), null)
  assert.equal(clashAddress(alias), null)
  const source = localEntrySource({ select, connections: async () => {
    change.run(alias.replace(candidate, old))
    return ['3.4.5.6']
  } })
  assert.equal(await source.address(query), '3.4.5.6')
  change.run(alias + '-other')
  assert.equal(await source.address(query), null)
  for (const invalid of [
    'invalid', alias.replace('https:', 'http:'), alias.replace(candidate, '127.0.0.1'),
    alias.replace(candidate, '198.18.0.2'), alias.replace(candidate, 'other.example'),
    alias.replace(candidate, 'user@' + candidate), alias.replace(candidate, candidate + ':9443'),
    alias.replace('subscribe', 'admin'), alias + '&token=other', alias.replace('test-only', '***'),
  ]) {
    change.run(invalid)
    assert.equal(select(), null)
  }
})

test('only one public, stable client connection qualifies', async () => {
  let current = selection
  let addresses = [candidate, candidate]
  const source = localEntrySource({ select: () => current, connections: async () => addresses })
  assert.equal(await source.address(query), candidate)
  addresses = [candidate, old]
  assert.equal(await source.address(query), null)
  addresses = [old]
  assert.equal(await source.address({ ...query, port: '41001' }), null)
  assert.equal(await source.address({ ...query, name: 'changed' }), null)
  for (const ip of ['127.0.0.1', '10.0.0.1', '198.18.0.1', '::1', '203.0.113.1', undefined]) assert.equal(isEntryAddress(ip), false)
  const switched = localEntrySource({ select: () => current, connections: async () => { current = null; return [old] } })
  assert.equal(await switched.address(query), null)
})

test('migrate verified mapping, isolate other accounts and mask display data', async t => {
  const { sync, state, applied } = await fixture(t)
  state.nodes.push({ id: 'two', providerId: 'other', raw })
  assert.deepEqual(applied(), [old, host])
  assert.equal(raw.server, host)
  assert.equal(sync.status('s').details[0].address, '1.2.*.*')
  assert.ok(!(await readFile(sync.file, 'utf8')).includes('test-only'))
  state.sub.url += 'changed'
  assert.deepEqual(applied(), [host, host])
})

test('standby never interrupts a working proxy and can recover a failed one after disconnect', async t => {
  const { sync, state, applied } = await fixture(t)
  state.live = true
  await sync.request()
  assert.equal(sync.status('s').details[0].standby, true)
  await sync.request()
  assert.equal(state.probes, 1)
  assert.deepEqual(applied(), [old])
  assert.equal(state.reloads, 0)
  state.live = false
  sync.source.selection = async () => null
  state.now += 301000
  await sync.request()
  assert.equal(state.reloads, 1)
  assert.deepEqual(applied(), [candidate])
  assert.equal(sync.status('s').details[0].standby, false)
})

test('changing selection, ambiguous names, wrong accounts and invalid candidates never cause reload', async t => {
  const { sync, state, applied } = await fixture(t)
  sync.source.selection = async () => ({ ...selection, account: 'other' })
  await sync.request()
  sync.source.selection = async () => selection
  state.nodes.push({ ...state.nodes[0], id: 'two' })
  await sync.request()
  state.nodes.pop()
  const changes = [candidate, old]
  sync.source.address = async () => changes.shift()
  await sync.request()
  assert.equal(state.probes, 0)
  sync.source.address = async () => candidate
  sync.probe = async () => false
  await sync.request()
  assert.equal(state.reloads, 0)
  assert.deepEqual(applied(), [old])
})

test('failed post-check restores generated core configuration, cache and previous live config', async t => {
  const { sync, state, applied, options } = await fixture(t)
  state.nodes.push({ id: 'unrelated', providerId: 'other', raw: { ...raw, name: 'other' } })
  const configPath = path.join(state.directory, 'config.yaml')
  const core = {
    configPath, statePath: path.join(state.directory, 'state.json'), entrySync: sync,
    definitionProvider: options.store.definitions, controllerUrl: '',
  }
  await ensureEmbeddedCore('', core)
  const before = await readFile(configPath, 'utf8')
  const cache = await readFile(sync.file, 'utf8')
  const reloads = []
  t.mock.method(globalThis, 'fetch', async url => {
    assert.match(url, /force=false$/)
    reloads.push(await readFile(configPath, 'utf8'))
    return new Response(null, { status: 204 })
  })
  sync.commit = change => applyEmbeddedSubscriptionChange('', change, { ...core, controllerUrl: 'http://localhost:12345' })
  sync.checkLive = async () => false
  await sync.request()
  assert.equal(reloads.length, 2)
  assert.ok(reloads[0].includes(candidate))
  assert.equal(reloads[0], before.replace(old, candidate))
  assert.equal(reloads[1], before)
  assert.equal(await readFile(configPath, 'utf8'), before)
  assert.equal(await readFile(sync.file, 'utf8'), cache)
  assert.deepEqual(applied(), [old, host])
})

test('pause persists and manual verification preserves an unchanged address', async t => {
  const { sync, options, state, applied } = await fixture(t)
  await sync.setEnabled('s', false)
  const restarted = new EntrySync(options)
  await restarted.initialize()
  await restarted.request()
  assert.equal(restarted.status('s').enabled, false)
  assert.equal(state.probes, 0)
  state.seen = null
  await restarted.request('s', 'manual')
  assert.equal(restarted.status('s').details[0].verifiedAt, state.now)
  assert.equal(state.reloads, 0)
  assert.deepEqual(applied(), [old])
})

test('an unbound host is learned without a reload and stale snapshots invalidate an update', async t => {
  const { sync, state, applied } = await fixture(t)
  sync.probe = async () => { state.sub.activeSnapshotId = 'new'; return true }
  await sync.request()
  assert.deepEqual(applied(), [old])
  sync.activeNodes = async () => new Set()
  await sync.request()
  assert.equal(state.reloads, 0)
  assert.deepEqual(applied(), [candidate])
})

test('a second healthy listener on the same host blocks rotation and expired standby is ignored', async t => {
  const { sync, state, applied } = await fixture(t)
  state.nodes.push({ id: 'two', providerId: 's', raw: { ...raw, name: 'second', port: 41002 } })
  sync.activeNodes = async () => new Set(['one', 'two'])
  sync.checkLive = async id => id === 'two'
  await sync.request()
  assert.equal(sync.status('s').details[0].standby, true)
  state.now += 86400001
  state.seen = null
  sync.checkLive = async () => false
  await sync.request('s', 'failure')
  assert.equal(state.reloads, 0)
  assert.equal(sync.status('s').details[0].standby, false)
  assert.deepEqual(applied(), [old, old])
})

test('a switch during validation and a changed port binding both cancel promotion', async t => {
  const { sync, state, applied } = await fixture(t)
  const samples = [candidate, candidate, old]
  sync.source.address = async () => samples.shift()
  await sync.request()
  assert.equal(state.probes, 1)
  sync.source.address = async () => candidate
  const bindings = [new Set(['one']), new Set(['new'])]
  sync.activeNodes = async () => bindings.shift()
  await sync.request()
  assert.equal(state.reloads, 0)
  assert.deepEqual(applied(), [old])
})
