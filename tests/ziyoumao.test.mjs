import assert from 'node:assert/strict'
import { once } from 'node:events'
import { mkdtemp, mkdir, readFile, rm, writeFile } from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'
import { DatabaseSync } from 'node:sqlite'
import test from 'node:test'
import express from 'express'
import { syncZiyoumaoMount } from '../scripts/ziyoumao-mount.mjs'
import { createMutationGate } from '../server/recovery/mutationGate.mjs'
import { registerZiyoumaoRoutes } from '../server/routes/ziyoumao.mjs'
import { SubscriptionStore } from '../server/subscriptions/store.mjs'
import { SubscriptionService } from '../server/subscriptions/service.mjs'
import { clashAddress, loadZiyoumaoProfiles } from '../server/subscriptions/ziyoumao.mjs'
import { containerDatabase, findZiyoumaoDatabase } from '../server/subscriptions/ziyoumaoPaths.mjs'
import { isZiyoumaoAddress } from '../shared/ziyoumao.js'
import { ensureEmbeddedCore } from '../server/embeddedCore.mjs'
import YAML from 'yaml'

test('local entry address only affects the verified host in the generated core config', async t => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'ppm-host-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const server = 'sample.freecatnodles.com'
  const hosts = path.join(root, 'ziyoumao-hosts.json')
  await writeFile(hosts, JSON.stringify({ [server]: '1.2.3.4', 'other.example': '1.2.3.4', 'blocked.freecatnodles.com': '127.0.0.1' }))
  const definitions = [server, 'other.example', 'blocked.freecatnodles.com', 'missing.freecatnodles.com', server].map((host, i) => ({
    id: String(i), raw: { server: host, type: 'trojan', port: 443, sni: i === 4 ? '' : 'tls.example' },
  }))
  const options = { statePath: path.join(root, 'state.json'), configPath: path.join(root, 'config.yaml'), controllerUrl: '', definitionProvider: () => definitions }
  await ensureEmbeddedCore('', options)
  const config = YAML.parse(await readFile(options.configPath, 'utf8'))
  assert.deepEqual(config.proxies.map(p => p.server), ['1.2.3.4', ...definitions.slice(1).map(d => d.raw.server)])
  assert.equal(config.proxies[0].sni, 'tls.example')
  assert.equal(definitions[0].raw.server, server)
  await rm(hosts)
  await ensureEmbeddedCore('', options)
  assert.equal(YAML.parse(await readFile(options.configPath, 'utf8')).proxies[0].server, server)
})

const url = token => 'https://frontsubapi.miaowuppaa.com/api/v1/client/subscribe?token=' + token

async function makeDatabase(t) {
  const root = await mkdtemp(path.join(os.tmpdir(), 'ppm-自由猫 测试-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const dir = path.join(root, 'ziyoumao', 'ziyoumao')
  await mkdir(dir, { recursive: true })
  const file = path.join(dir, 'database.sqlite')
  const db = new DatabaseSync(file)
  db.exec('CREATE TABLE profiles(id INTEGER PRIMARY KEY,label TEXT,url TEXT)')
  const add = db.prepare('INSERT INTO profiles VALUES(?,?,?)')
  add.run(3, 'first', url('syntheticA'))
  add.run(27, 'second', url('syntheticB') + '&flag=other')
  add.run(95, 'broken', 'http://localhost/')
  db.close()
  return { file, root }
}

test('only local profiles can map rotating public IPv4 aliases to the pinned HTTPS host', async t => {
  const { file } = await makeDatabase(t)
  const token = 'a'.repeat(32)
  const alias = url(token).replace('frontsubapi.miaowuppaa.com', '8.8.8.8')
  const db = new DatabaseSync(file)
  try {
    const insert = db.prepare('INSERT INTO profiles(url) VALUES (?)')
    for (const value of [
      alias, alias.replace('8.8.8.8', '127.0.0.1'), alias.replace('https', 'http'),
      alias + '&token=b', alias.replace('8.8.8.8', 'example.org'), alias.replace('8.8.8.8', '8.8.8.8:8443'),
      alias.replace('subscribe', 'other'), alias.slice(0, -1),
    ]) insert.run(value)
  } finally { db.close() }
  const manual = await loadZiyoumaoProfiles(await readFile(file))
  const local = await loadZiyoumaoProfiles(null, () => file)
  assert.equal(manual.length, 2)
  assert.deepEqual(local.map(p => p.url), [...manual.map(p => p.url), url(token) + '&flag=clash'])
})

test('subscription names survive updates and reads without exposing the address', async t => {
  const store = new SubscriptionStore({ masterKey: 'subscription-name-test-only' })
  t.after(() => store.close())
  const service = new SubscriptionService({ store })
  const id = store.insertSubscription({ name: '第三方代理软件', sourceType: 'url', url: url('syntheticA') })
  for (const name of ['自由猫', '另一名称']) {
    assert.equal((await service.update(id, { name })).name, name)
    const [listed] = service.list()
    assert.equal(listed.name, name)
    assert(!listed.url.includes('syntheticA'))
  }
  await assert.rejects(service.update(id, { name: '   ' }), /订阅名称不能为空/)
})

test('per-user discovery, custom paths, opt out and missing installations', async t => {
  const { file, root } = await makeDatabase(t)
  assert.equal(findZiyoumaoDatabase({ PPM_ZIYOUMAO_DB: file }), file)
  if (process.platform === 'win32') {
    assert.equal(findZiyoumaoDatabase({ APPDATA: root }), file)
    assert.equal(findZiyoumaoDatabase({ APPDATA: 'Z:\\missing', LOCALAPPDATA: root }), file)
  }
  assert.equal(findZiyoumaoDatabase({ APPDATA: root, PPM_ZIYOUMAO_DB: 'off' }), null)
  assert.equal(findZiyoumaoDatabase({ PPM_ZIYOUMAO_DB: path.join(root, 'missing', 'database.sqlite') }), null)
})

test('mount follows drive changes without touching other volumes or creating missing files', () => {
  const data = { type: 'volume', target: '/data', source: 'persistent' }
  const service = { volumes: [data] }
  assert.equal(syncZiyoumaoMount(service, 'C:\\Users\\a\\database.sqlite'), true)
  const custom = 'E:\\另一个 设备\\database.sqlite'
  assert.equal(syncZiyoumaoMount(service, custom), true)
  assert.deepEqual(service.volumes, [data, { type: 'bind', target: containerDatabase, source: '/run/desktop/mnt/host/e/另一个 设备/database.sqlite', read_only: true, bind: { create_host_path: false } }])
  assert.equal(syncZiyoumaoMount(service, custom), false)
  syncZiyoumaoMount(service, null)
  assert.deepEqual(service.volumes, [data])
})

test('only the provider endpoint is converted and the flag is set once', () => {
  const address = url('a') + '&flag=clash'
  assert.equal(clashAddress(address + '&flag=wrong#discard'), address)
  for (const value of [null, url(''), url('x&token=b'), url('x').replace('https:', 'http:'), url('x').replace('.com/', '.com.evil/'), url('x').replace('subscribe', 'admin')]) {
    assert.equal(clashAddress(value), null)
  }
})

async function fixture(t) {
  const { file } = await makeDatabase(t)
  const store = new SubscriptionStore({ filename: ':memory:', masterKey: 'synthetic-test-only' })
  const state = { type: 'session', reject: false, audit: [], headers: [] }
  const service = new SubscriptionService({ store, fetchOptions: {
    allowPrivateNetworks: true,
    request: async (address, options) => {
      state.headers.push(options.headers)
      assert.equal(address.searchParams.get('flag'), 'clash')
      return new Response(state.reject ? 'invalid' : 'proxies: [{name: demo, type: http, server: demo.invalid, port: 80}]', { headers: { etag: 'old' } })
    },
  } })
  const app = express()
  app.use(express.json())
  app.use((req, _res, next) => { req.auth = { username: 'test-user', type: state.type }; next() })
  registerZiyoumaoRoutes(app, {
    subscriptionService: service, mutationGate: createMutationGate(), locate: () => state.missing ? null : file,
    auditStore: { record: event => state.audit.push(event) },
  })
  const server = app.listen(0, '127.0.0.1')
  await once(server, 'listening')
  t.after(() => { server.close(); store.close() })
  const post = async (action, data = {}, status = 200) => {
    const raw = Buffer.isBuffer(data)
    const response = await fetch('http://127.0.0.1:' + server.address().port + '/api/ziyoumao/' + action, {
      method: 'POST', headers: { 'Content-Type': raw ? 'application/octet-stream' : 'application/json' },
      body: raw ? data : JSON.stringify(data),
    })
    assert.equal(response.status, status)
    assert.equal(response.headers.get('cache-control'), 'no-store')
    const result = await response.json()
    if (action !== 'copy') assert.doesNotMatch(JSON.stringify(result), /synthetic[AB]/)
    return result
  }
  return { post, state, store, file }
}

test('interactive session required, local file fallback works, discovery is read-only', async t => {
  const { post, state, store, file } = await fixture(t)
  const bytes = await readFile(file)
  for (state.type of ['token', 'local']) await post('profiles', {}, 403)
  state.type = 'session'
  state.missing = true
  await post('profiles', { path: file }, 400)
  await post('profiles', Buffer.from('invalid'), 400)
  const { profiles } = await post('profiles', bytes)
  assert.equal(profiles.length, 2)
  assert.equal(state.headers.length, 0)
  assert.equal((await post('preview', profiles[0])).nodeCount, 1)
  await post('copy', { ticket: 'expired' }, 409)
  assert.equal((await post('copy', profiles[1])).url, url('syntheticB') + '&flag=clash')
  assert.equal(store.list().length, 0)
  assert.deepEqual(await readFile(file), bytes)
  assert.doesNotMatch(JSON.stringify(state.audit), /synthetic[AB]/)
})

test('import, same-ID replacement, rollback, duplicate prevention and masked cards', async t => {
  const { post, state, store } = await fixture(t)
  const { profiles: [first, second] } = await post('profiles')
  const original = await post('import', { ticket: first.ticket, name: 'keep', priority: 8, url: 'https://example.invalid' }, 201)
  assert.ok(isZiyoumaoAddress(original.url))
  const id = original.id
  assert.equal((await post('copy', { id })).url, clashAddress(url('syntheticA')))
  await post('import', first, 409)
  const ids = store.nodeIds(id)
  state.reject = true
  await post('import', { id, ticket: second.ticket }, 400)
  assert.equal(store.get(id).activeSnapshotId, original.activeSnapshotId)
  assert.equal((await post('copy', { id })).url, clashAddress(url('syntheticA')))
  state.reject = false
  const updated = await post('import', { id, ticket: second.ticket })
  assert.equal(state.headers.at(-1)['If-None-Match'], undefined)
  assert.equal(updated.name, 'keep')
  assert.equal(updated.priority, 8)
  assert.equal(updated.id, id)
  assert.deepEqual(store.nodeIds(id), ids)
  assert.equal((await post('copy', { id })).url, clashAddress(url('syntheticB')))
  await post('import', first, 201)
  await post('import', { id, ticket: first.ticket }, 409)
  assert.equal((await post('copy', { id })).url, clashAddress(url('syntheticB')))
  assert.doesNotMatch(JSON.stringify(state.audit), /synthetic[AB]/)
})
