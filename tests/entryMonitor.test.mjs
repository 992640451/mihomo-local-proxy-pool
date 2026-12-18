import test from 'node:test'
import assert from 'node:assert/strict'
import { runInNewContext } from 'node:vm'
import { once } from 'node:events'
import { DatabaseSync } from 'node:sqlite'
import { mkdir, mkdtemp, readFile, readdir, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { createServer } from 'node:http'
import express from 'express'
import { ensureEmbeddedCore } from '../server/embeddedCore.mjs'
import { EntryMonitor } from '../server/subscriptions/entryMonitor.mjs'
import { EntryCollector, watchProfile } from '../server/subscriptions/entryCollector.mjs'
import { EntryTiming } from '../server/subscriptions/entryTiming.mjs'
import { buildPlan, hash, scriptHash } from '../server/subscriptions/entryPlan.mjs'
import { verifiedExit } from '../server/subscriptions/entryProbe.mjs'
import { entryAccount } from '../server/subscriptions/entrySource.mjs'
import { createMutationGate } from '../server/recovery/mutationGate.mjs'
import { registerZiyoumaoRoutes } from '../server/routes/ziyoumao.mjs'
import { createBridgeServer } from '../server/devices/bridgeServer.mjs'
import { BridgeClient } from '../server/devices/bridge.mjs'

const raw = { type: 'trojan', name: '🇺🇸 BV美国2-5｜媒体AI', server: 'test.freecatnodles.com', port: 20252, sni: 'example.com', password: 'never-show' }
const defs = [{ id: 'n', raw }]
const ports = { 17902: { nodeIds: ['n'] }, 17904: { enabled: false, nodeIds: ['other'] } }
const settings = { enabled: true, speed: 'fast', extra: [] }
const plan = buildPlan(defs, ports, settings)
const url = 'https://frontsubapi.miaowuppaa.com/api/v1/client/subscribe?token=fixture'
const account = entryAccount(url)
const event = (at, ip = '8.8.8.8') => ({ at, port: raw.port, ip })

async function temp(t) {
  const dir = await mkdtemp(path.join(tmpdir(), 'ppm-observer-'))
  t.after(() => rm(dir, { force: true, recursive: true }))
  return dir
}

test('script selects unique bound names, ignores unusable port fields and preserves user config', () => {
  const list = [...defs, { id: 'other', raw: { ...raw, name: 'a");throw Error();//' } }]
  const p = buildPlan(list, ports, settings)
  assert.equal(p.digest, plan.digest)
  assert.doesNotMatch(p.script, /never-show|freecatnodles|fixture/)
  assert.equal(scriptHash('\ufeff' + p.script.replaceAll('\n', '\r\n')), p.digest)
  const extra = buildPlan(list, ports, { ...settings, extra: ['other'] })
  const main = runInNewContext(extra.script + '\nmain')
  const config = { proxies: [{ name: 'BV美国2-5|媒体AI', port: NaN }, list[1].raw],
    'proxy-groups': [{ name: 'old' }], rules: ['MATCH,DIRECT'] }
  const original = structuredClone(config)
  const result = main(config)
  assert.deepEqual(config, original)
  assert.deepEqual(result.rules, original.rules)
  const groups = result['proxy-groups']
  assert.equal(groups.length, 3)
  assert.equal(groups[0].name, 'old')
  assert.equal(groups[1].interval, 15)
  assert.equal(groups[2].interval, 21)
  assert.equal(groups[2].lazy, false)
  assert.equal(groups[1].proxies[0], config.proxies[0].name)
  assert.equal(groups[2].hidden, true)
  assert.equal(main(result), result)
  const duplicate = { ...config, proxies: [...config.proxies, raw] }
  const missing = { ...config, proxies: [raw] }
  assert.equal(main(duplicate), duplicate)
  assert.equal(main(missing), missing)
  assert.ok(buildPlan([...defs, { id: 'x', raw }], ports, settings).issue)
  assert.ok(buildPlan(defs, {}, settings).issue)
  assert.ok(buildPlan(defs, ports, { ...settings, extra: ['missing'] }).issue)
  assert.throws(() => buildPlan(defs, ports, { ...settings, speed: '__proto__' }))
})

test('three shared-port timers replay observed timings, rejecting overlaps even with one missing socket', () => {
  const ticks = [15088,21102,27071,30073,42087,45149,54104,60087,63104,75104,81088,84072,90087,105056,105056,108056,120104,126072,135073,135073,147102,150056,162103,165088,168087,180057]
  for (const times of [ticks, [...new Set(ticks)]]) {
    const t = new EntryTiming([15, 21, 27].map(interval => ({ key: interval, interval, port: raw.port })))
    const samples = []
    for (let now = 5000; now <= 185000; now += 5000) {
      samples.push(...t.collect(times.filter(at => at > now - 5000 && at <= now).map(at => event(at)), now))
    }
    assert.equal(t.ready, 3)
    assert.equal(samples.length, 22)
    assert.ok(samples.every(s => Math.round(s.at / 1000) % s.key === 0))
    assert.ok(samples.every(s => ![105056, 135073].includes(s.at)))
    assert.deepEqual(t.collect(times.map(at => event(at)), 186000), [])
  }
})

test('insufficient timing evidence, private destinations and concurrent sockets are not candidates', () => {
  const t = new EntryTiming(plan.targets)
  assert.deepEqual(t.collect([event(15000), event(30000)], 35000), [])
  assert.deepEqual(t.collect([event(45000, '127.0.0.1'), event(60000), event(60900)], 64000).map(s => s.at), [15000, 30000])
  assert.deepEqual(t.collect([event(75100)], 75500), [])
  assert.equal(t.collect([], 79000).length, 1)
})

test('only an exact applied script and matching local account allow observation', async t => {
  const dir = await temp(t)
  const file = path.join(dir, 'database.sqlite')
  const db = new DatabaseSync(file)
  db.exec('CREATE TABLE profiles(id INTEGER, url TEXT, overwrite_type TEXT, script_id INTEGER)')
  db.prepare('INSERT INTO profiles VALUES(2,?,?,?)').run(url, 'script', 17)
  db.close()
  await writeFile(path.join(dir, 'shared_preferences.json'), JSON.stringify({ 'flutter.config': JSON.stringify({ currentProfileId: 2 }) }))
  await mkdir(path.join(dir, 'scripts'))
  const script = path.join(dir, 'scripts', '17.js')
  await writeFile(script, 'custom')
  const profile = a => watchProfile(a, () => file)
  assert.equal(profile(hash('other')).state, 'unmatched')
  assert.equal(profile(account).state, 'conflict')
  const query = { account, digest: plan.digest, ports: [raw.port] }
  let feed, stops = 0
  const collector = new EntryCollector(profile, (_, line) => { feed = line; return () => stops++ })
  t.after(() => collector.close())
  assert.equal(collector.poll(query).state, 'conflict')
  await writeFile(script, plan.script)
  assert.equal(collector.poll({ ...query, checkOnly: true }).state, 'installed')
  assert.equal(feed, undefined)
  assert.throws(() => collector.poll({ ...query, ports: ['bad'] }))
  assert.equal(collector.poll(query).state, 'starting')
  const now = Date.now()
  feed(now + ' 1 2 watching 40:20252:8.8.8.8')
  feed((now + 100) + ' 1 2 watching 40:20252:8.8.8.8,41:20252:8.8.4.4')
  const result = collector.poll(query)
  assert.deepEqual(result.events, [event(now + 100, '8.8.4.4')])
  assert.deepEqual(collector.poll(query).events, [])
  feed((now + 200) + ' 1 2 connected')
  assert.notEqual(collector.poll(query).epoch, result.epoch)
  await writeFile(script, plan.script + '// changed')
  assert.equal(collector.poll(query).state, 'outdated')
  assert.equal(stops, 1)
})

async function listen(t, server) {
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  t.after(() => server.close())
  return 'http://127.0.0.1:' + server.address().port
}

test('Docker observer shares authenticated bridge without requiring ADB devices', async t => {
  const token = hash('test')
  const collector = new EntryCollector(() => ({ state: 'install' }))
  const base = await listen(t, createBridgeServer(token, undefined, undefined, null, collector))
  const query = { account, digest: plan.digest, ports: [raw.port], checkOnly: true }
  assert.equal((await new BridgeClient(token, base + '/adb').poll(query)).state, 'install')
  await assert.rejects(new BridgeClient(hash('wrong'), base + '/adb').poll(query), { code: 'BRIDGE_AUTH' })
})

async function fixture(t) {
  const directory = await temp(t)
  const sub = { id: 's', enabled: true, account, activeSnapshotId: 'before' }
  const env = { version: 1, device: 'one', network: 'lan', epoch: 'a', now: 49000, events: [] }
  const state = { env, sub, directory, calls: 0, probes: 0, answer: { country: 'US', latency: 130 } }
  const options = { directory, loadPorts: async () => ports, gate: createMutationGate(),
    clock: () => 100000000 + env.now,
    catalog: { subscriptions: () => [sub], nodes: () => defs, status: () => ({ details: [] }) },
    source: { poll({ checkOnly }) {
      if (checkOnly) return { ...env, state: 'installed' }
      state.calls++
      return { ...env, state: 'watching', events: env.events.splice(0) }
    } },
    probe: async () => { state.probes++; state.onProbe?.(); return state.answer },
  }
  const monitor = new EntryMonitor(options)
  await monitor.initialize()
  return { monitor, options, state, rows: async () => (await monitor.status('s')).nodes[0].candidates }
}

test('disabled by default, verified cache is independent, masked and scoped to machine, network and account', async t => {
  const { monitor, options, state, rows } = await fixture(t)
  await monitor.request()
  assert.equal(state.calls, 0)
  state.env.events.push(event(15000), event(30000), event(45000, '8.8.4.4'))
  await monitor.saveSettings('s', settings)
  assert.equal(state.probes, 1)
  assert.equal((await rows()).filter(c => c.verified).length, 1)
  assert.doesNotMatch(JSON.stringify(await monitor.status('s')), /8\.8\.8\.8|never-show|fixture/)
  assert.deepEqual(await readdir(state.directory), ['entry-observations.json'])
  assert.doesNotMatch(await readFile(monitor.file, 'utf8'), /never-show|fixture/)
  const restarted = new EntryMonitor(options)
  await restarted.initialize()
  assert.equal((await restarted.status('s')).nodes[0].candidates.length, 2)
  for (const [obj, key] of [[state.env, 'device'], [state.env, 'network'], [state.sub, 'account']]) {
    const old = obj[key]
    obj[key] = hash('new')
    assert.equal((await restarted.status('s')).nodes[0].candidates.length, 0)
    obj[key] = old
  }
  state.env.now += 86400001
  assert.ok((await rows()).every(c => !c.verified))
  await monitor.saveSettings('s', { ...settings, enabled: false })
  const calls = state.calls
  await monitor.request('s', 'manual')
  assert.equal(state.calls, calls)
})

test('failed checks back off, changed snapshot or network discards the in-flight result', async t => {
  for (const scenario of ['fail', 'network', 'snapshot']) {
    const { monitor, state, rows } = await fixture(t)
    if (scenario === 'fail') state.answer = false
    if (scenario === 'network') state.onProbe = () => { state.env.network = 'changed' }
    if (scenario === 'snapshot') state.onProbe = () => { state.sub.activeSnapshotId = 'changed' }
    state.env.events.push(event(15000), event(30000), event(45000))
    await monitor.saveSettings('s', settings)
    assert.equal(state.probes, 1)
    if (scenario === 'fail') {
      assert.ok((await rows())[0].failedAt)
      await monitor.request()
      assert.equal(state.probes, 1)
    } else assert.deepEqual(await rows(), [])
  }
})

test('limits observations to five and does not combine evidence across core restarts', async t => {
  const { monitor, state, rows } = await fixture(t)
  for (const epoch of ['a', 'b']) {
    state.env.epoch = epoch
    state.env.now = 93000
    for (let i = 1; i <= 6; i++) state.env.events.push(event(i * 15000, '8.8.8.' + i))
    if (epoch === 'a') await monitor.saveSettings('s', settings)
    else await monitor.request()
    assert.equal((await rows()).length, 5)
    assert.equal(state.probes, 0)
  }
})

test('exit verification requires two successful, consistent samples in the expected region', () => {
  const result = { successes: 2, samples: ['US', 'US'].map(countryCode => ({ ok: true, countryCode, latencyMs: 10 })) }
  assert.deepEqual(verifiedExit(raw.name, result), { country: 'US', latency: 10 })
  assert.equal(verifiedExit('新加坡', result), false)
  result.samples[1].countryCode = 'JP'
  assert.equal(verifiedExit(raw.name, result), false)
  assert.equal(verifiedExit(raw.name, { successes: 0, samples: [] }), false)
})

test('management endpoints are session only, reject outdated scripts and expose no raw proxy', async t => {
  const { monitor, state } = await fixture(t)
  const app = express()
  app.use(express.json())
  app.use((req, res, next) => { req.auth = { type: req.headers.test }; next() })
  registerZiyoumaoRoutes(app, { subscriptionService: {}, mutationGate: createMutationGate(), entrySync: monitor })
  const base = await listen(t, createServer(app)) + '/api/ziyoumao/entries'
  const headers = { test: 'session', 'content-type': 'application/json' }
  assert.equal((await fetch(base + '/s')).status, 403)
  const sync = (await (await fetch(base + '/s', { headers })).json()).sync
  assert.equal(sync.enabled, false)
  assert.equal(sync.supported, true)
  assert.equal((await fetch(base + '/s/script?revision=wrong', { headers })).status, 409)
  const code = await fetch(base + '/s/script?revision=' + sync.revision, { headers })
  assert.equal(code.status, 200)
  assert.doesNotMatch(await code.text(), /never-show|fixture/)
  const save = await fetch(base + '/s', { method: 'POST', headers, body: JSON.stringify(settings) })
  assert.equal(save.status, 200)
  assert.equal((await save.json()).sync.readOnly, true)
  assert.equal(state.probes, 0)
})

test('unchanged core configuration is detected on restart, changes still require reconciliation', async t => {
  const dir = await temp(t)
  const options = { controllerUrl: '', statePath: path.join(dir, 'state.json'), configPath: path.join(dir, 'config.yaml'),
    definitionProvider: () => [], controllerSecret: 'fixture' }
  assert.equal((await ensureEmbeddedCore(null, options)).unchangedConfig, false)
  assert.equal((await ensureEmbeddedCore(null, options)).unchangedConfig, true)
  assert.equal((await ensureEmbeddedCore(null, { ...options, controllerSecret: 'new-fixture' })).unchangedConfig, false)
})

test('no signal after calibration period warns but cannot trigger a probe or change a route', async t => {
  const { monitor, state, options } = await fixture(t)
  await monitor.saveSettings('s', settings)
  assert.equal((await monitor.status('s')).delayed, false)
  for (let i = 0; i < 14; i++) {
    state.env.now += 5000
    await monitor.request()
  }
  assert.equal((await monitor.status('s')).delayed, true)
  assert.equal(state.probes, 0)
  await writeFile(monitor.file, '{"version":1,"settings":{},"caches":{"corrupt":{}}}')
  const restarted = new EntryMonitor(options)
  await restarted.initialize()
  assert.equal((await restarted.status('s')).state, 'cacheError')
  await assert.rejects(restarted.saveSettings('s', settings))
})
