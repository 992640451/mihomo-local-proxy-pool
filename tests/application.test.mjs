import assert from 'node:assert/strict'
import { once } from 'node:events'
import { existsSync } from 'node:fs'
import { mkdtemp, rm, writeFile } from 'node:fs/promises'
import { createServer } from 'node:net'
import os from 'node:os'
import path from 'node:path'
import test from 'node:test'
import { setImmediate } from 'node:timers/promises'
import { resolveConfig } from '../server/runtime/config.mjs'
import { openStores } from '../server/runtime/stores.mjs'
import { createBackgroundTasks } from '../server/runtime/background.mjs'
import { SessionStore } from '../server/sessionStore.mjs'

test('runtime defaults preserve legacy memory storage, timeouts and split data roots', () => {
  const legacy = resolveConfig({ AUTH_SESSION_IDLE_SECONDS: '1', AUTH_SESSION_MAX_SECONDS: '12' })
  assert.equal(legacy.files.subscriptions, null)
  assert.equal(legacy.files.audit, ':memory:')
  assert.equal(legacy.auth.sessionIdleMs, 60000)
  assert.equal(legacy.auth.sessionAbsoluteMs, 300000)
  const config = resolveConfig({
    SUBSCRIPTION_MODE: 'NATIVE', SUBSCRIPTION_DB: 'catalog/sub.sqlite', AUTH_SESSION_DB: 'auth/session.sqlite',
    EMBEDDED_CORE_STATE_PATH: 'core/state.json', NODE_ENV: 'production', AUTH_REMEMBER_IDLE_SECONDS: '60',
  })
  assert.equal(config.files.tokens, path.resolve('catalog/api-tokens.sqlite'))
  assert.equal(config.files.browser, path.resolve('catalog/browser-integrations.sqlite'))
  assert.equal(config.files.proxySessions, path.resolve('core/proxy-sessions.sqlite'))
  assert.equal(config.auth.rememberedSessionIdleMs, config.auth.sessionIdleMs)
  assert.equal(config.roxyHost, 'host.docker.internal')
  assert.equal(resolveConfig({ NODE_ENV: 'production', PPM_PORTABLE: '1' }).roxyHost, '127.0.0.1')
})

test('partial store initialization closes prior handles and rejects invalid keys before migration', async t => {
  const dir = await mkdtemp(path.join(os.tmpdir(), 'ppm-open-'))
  t.after(() => rm(dir, { recursive: true, force: true }))
  const filename = path.join(dir, 'subscriptions.sqlite')
  const close = t.mock.method(SessionStore.prototype, 'close')
  assert.throws(() => openStores(resolveConfig({ SUBSCRIPTION_MODE: 'native', SUBSCRIPTION_DB: filename })), /SUBSCRIPTION_MASTER_KEY/)
  assert.equal(close.mock.callCount(), 1)
  assert.equal(existsSync(filename), false)
})

test('import is inert, failed listen is retryable, concurrent starts and stops share one lifetime', async t => {
  const dir = await mkdtemp(path.join(os.tmpdir(), 'ppm-lifetime-'))
  const previous = process.env
  const sessions = path.join(dir, 'sessions.sqlite')
  const blocker = createServer()
  blocker.listen(0, '127.0.0.1')
  await once(blocker, 'listening')
  process.env = {
    NODE_ENV: 'production', SUBSCRIPTION_MODE: 'native', SUBSCRIPTION_DB: path.join(dir, 'subscriptions.sqlite'),
    SUBSCRIPTION_MASTER_KEY: 'runtime-test-secret', AUTH_SESSION_DB: sessions, PPM_UPDATE_DIR: dir,
  }
  let api
  t.after(async () => {
    process.env = previous
    blocker.close()
    await api?.stopApplication()
    await rm(dir, { recursive: true, force: true })
  })
  api = await import('../server/index.mjs')
  assert.equal(existsSync(sessions), false)
  const close = t.mock.method(SessionStore.prototype, 'close')
  await assert.rejects(api.startApplication({ port: blocker.address().port }), { code: 'EADDRINUSE' })
  assert.equal(close.mock.callCount(), 1)
  const start = () => api.startApplication({ port: 0 })
  const [first, second] = await Promise.all([start(), start()])
  assert.equal(first.server, second.server)
  const base = 'http://127.0.0.1:' + first.port
  assert.equal((await fetch(base + '/healthz')).status, 200)
  assert.equal((await fetch(base + '/internal/update-ready')).status, 403)
  await writeFile(path.join(dir, 'control.key'), 'test-control')
  const ready = await fetch(base + '/internal/update-ready', { headers: { Authorization: 'Bearer test-control' } })
  assert.equal((await ready.json()).ready, true)
  await writeFile(path.join(dir, 'maintenance.json'), '{}')
  assert.equal((await fetch(base + '/api/auth/login', { method: 'POST' })).status, 503)
  const stopped = api.stopApplication()
  assert.equal(stopped, api.stopApplication())
  const restarted = await start()
  assert.equal(first.server.listening, false)
  assert.notEqual(first.server, restarted.server)
  assert.equal(restarted.server.listening, true)
  await api.stopApplication()
  assert.equal(close.mock.callCount(), 3)
})

test('maintenance does not resume while background tasks are still stopping', async t => {
  t.mock.timers.enable({ apis: ['setTimeout'] })
  const events = []
  let maintenance = false, release
  const waiting = new Promise(resolve => { release = resolve })
  const background = createBackgroundTasks({
    inMaintenance: () => maintenance,
    subscriptionService: { startScheduler: () => events.push('on'), stopScheduler: () => events.push('off') },
    observationService: { start() {}, stop: () => waiting },
    deviceService: { start() {}, async stop() {} },
  })
  await background.start()
  maintenance = true
  t.mock.timers.tick(500)
  maintenance = false
  t.mock.timers.tick(1500)
  await setImmediate()
  assert.deepEqual(events, ['on', 'off'])
  release()
  await setImmediate()
  t.mock.timers.tick(500)
  await setImmediate()
  assert.deepEqual(events, ['on', 'off', 'on'])
  await background.stop()
  t.mock.timers.tick(500)
  assert.deepEqual(events, ['on', 'off', 'on', 'off'])
})
