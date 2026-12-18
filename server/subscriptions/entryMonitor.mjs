import path from 'node:path'
import { readJson, writeJson } from '../updates/files.mjs'
import { isEntryAddress } from './entrySource.mjs'
import { buildPlan, hash, preferences } from './entryPlan.mjs'
import { EntryTiming } from './entryTiming.mjs'
import { verifyEntryExit } from './entryProbe.mjs'

const day = 86400000
const defaults = { enabled: false, speed: 'balanced', extra: [] }
const mask = ip => ip.split('.').slice(0, 2).join('.') + '.*.*'
const recent = (value, now) => Number.isSafeInteger(value) && value <= now && now - value < day
const fresh = (item, now) => recent(item.lastSeen, now) && recent(item.verifiedAt, now) && !item.failedAt
const isRecord = value => value && typeof value === 'object' && !Array.isArray(value)

// This store has no reference to the live controller, configuration writer or
// promotion queue. Neither a manual check nor a timer can activate a candidate.
export class EntryMonitor {
  constructor({ directory, catalog, source, loadPorts, gate, probe = verifyEntryExit, clock = Date.now }) {
    Object.assign(this, { catalog, source, loadPorts, gate, probe, clock })
    this.file = path.join(directory, 'entry-observations.json')
    this.sessions = new Map()
    this.data = { version: 1, settings: {}, caches: {} }
    this.running = null
  }

  async initialize() {
    try {
      const saved = await readJson(this.file)
      if (!saved) return
      if (saved.version !== 1 || !isRecord(saved.settings) || !isRecord(saved.caches)) throw new Error()
      for (const cache of Object.values(saved.caches)) {
        if (!isRecord(cache?.nodes)) throw new Error()
        for (const rows of Object.values(cache.nodes)) {
          if (!Array.isArray(rows) || rows.length > 5 || rows.some(c => !isEntryAddress(c?.ip) ||
              !Number.isSafeInteger(c.lastSeen) || !Number.isSafeInteger(c.sightings))) throw new Error()
        }
      }
      for (const item of Object.values(saved.settings)) preferences(item)
      this.data = saved
    } catch { this.unreadable = true }
  }

  start() {
    if (this.timer || !this.source || this.unreadable) return
    this.timer = setInterval(() => this.request(), 5000)
    this.timer.unref()
    this.request()
  }

  async stop() {
    clearInterval(this.timer)
    this.timer = null
    await this.running
    this.source?.close?.()
    this.sessions.clear()
  }

  subscriptions() { return this.catalog.subscriptions().map(sub => ({ ...sub })) }
  subscription(id) { return this.subscriptions().find(s => s.id === id) }
  settings(sub) { return this.data.settings[sub.account] || defaults }

  async plan(sub, settings = this.settings(sub)) {
    return buildPlan(this.catalog.nodes(sub.id), await this.loadPorts(), settings)
  }

  async inspect(sub, plan, checkOnly) {
    if (this.unreadable) return { state: 'cacheError' }
    if (!this.source) return { state: 'unsupported' }
    if (plan.issue) return { state: 'plan' }
    try {
      const reply = await this.source.poll({ account: sub.account, digest: plan.digest,
        ports: [...new Set(plan.targets.map(n => n.port))], checkOnly })
      return reply?.version === 1 ? reply : { state: 'upgrade' }
    } catch (error) {
      return { state: error.code === 'INVALID_BRIDGE_OPERATION' ? 'upgrade' : 'bridgeOffline' }
    }
  }

  async status(id) {
    const sub = this.subscription(id)
    if (!sub) return null
    const settings = this.settings(sub)
    const plan = await this.plan(sub)
    const session = this.sessions.get(sub.account)
    const matches = session && (session.digest === plan.digest || session.env.state === 'error')
    const current = matches && session.snapshot === sub.activeSnapshotId ? session : null
    const env = current?.env || await this.inspect(sub, plan, true)
    const now = this.clock()
    const scope = this.scope(sub, env)
    const cache = this.data.caches[scope]?.nodes || {}
    const legacy = this.catalog.status(id)
    const calibrationMs = 4000 * Math.max(0, ...plan.targets.map(n => n.interval || 0))
    return {
      ...legacy, supported: !!this.source, enabled: settings.enabled, speed: settings.speed, extra: settings.extra,
      state: !sub.enabled ? 'disabled' : env.state, issue: plan.issue, revision: plan.revision,
      busy: !!this.running && !!this.probing, checkedAt: current?.checkedAt, skipped: current?.timing?.skipped || 0,
      ready: current?.timing?.ready || 0, readOnly: true,
      delayed: env.state === 'watching' && now - current?.startedAt > calibrationMs &&
        current.timing?.ready < plan.targets.length,
      nodes: plan.nodes.map(n => ({
        id: n.id, name: n.name, port: n.port, bindings: n.bindings, interval: n.interval,
        candidates: (cache[n.key] || []).map(c => ({
          address: mask(c.ip), sightings: c.sightings, lastSeen: c.lastSeen, verifiedAt: c.verifiedAt,
          failedAt: c.failedAt, country: c.country, latency: c.latency, verified: fresh(c, now),
        })),
      })),
    }
  }

  scope(sub, env) {
    return env.device && env.network ? hash([sub.account, env.device, env.network].join('/')) : null
  }

  async saveSettings(id, input) {
    if (this.unreadable || this.running) throw new Error('busy')
    const sub = this.subscription(id)
    const settings = preferences(input)
    if (!sub || !sub.enabled) throw new Error('missing')
    this.running = (async () => {
      const plan = await this.plan(sub, settings)
      const pausing = this.settings(sub).enabled && !settings.enabled
      if (!pausing && plan.issue && (settings.enabled || settings.extra.length)) throw new Error(plan.issue)
      const latest = this.subscription(id)
      if (latest?.account !== sub.account || latest.activeSnapshotId !== sub.activeSnapshotId) throw new Error('stale')
      const data = structuredClone(this.data)
      data.settings[sub.account] = settings
      await writeJson(this.file, data)
      this.data = data
      this.sessions.delete(sub.account)
      if (!settings.enabled) this.source?.close?.()
    })().finally(() => { this.running = null })
    await this.running
    if (settings.enabled) await this.request(id)
  }

  request(id, reason = 'timer') {
    if (this.running) return this.running
    if (!this.source || this.unreadable || !Object.values(this.data.settings).some(s => s.enabled)) return Promise.resolve()
    this.running = this.gate.runMutation(async () => {
      const active = this.subscriptions().filter(s => s.enabled && this.settings(s).enabled)
      for (const key of this.sessions.keys()) if (!active.some(s => s.account === key)) this.sessions.delete(key)
      let budget = 1
      for (const sub of active) {
        if (id && id !== sub.id) continue
        try {
          if (await this.scan(sub, budget, reason === 'manual')) budget--
        } catch {
          this.sessions.set(sub.account, { snapshot: sub.activeSnapshotId, checkedAt: this.clock(), env: { state: 'error' } })
        }
      }
    }).catch(() => {}).finally(() => { this.probing = false; this.running = null })
    return this.running
  }

  async scan(sub, budget, manual) {
    const plan = await this.plan(sub)
    const env = await this.inspect(sub, plan, false)
    const now = this.clock()
    const scope = this.scope(sub, env)
    const signature = hash(JSON.stringify([scope, plan.digest, sub.activeSnapshotId, env.epoch, env.state]))
    let session = this.sessions.get(sub.account)
    if (session?.signature !== signature || now - session.checkedAt > 30000 || now < session.checkedAt) {
      session = { signature, startedAt: now, snapshot: sub.activeSnapshotId, digest: plan.digest }
      this.sessions.set(sub.account, session)
    }
    session.checkedAt = now
    session.env = { state: env.state, device: env.device, network: env.network }
    if (!scope || env.state !== 'watching' || !env.epoch || !Array.isArray(env.events)) return false
    session.timing ||= new EntryTiming(plan.targets)
    const samples = session.timing.collect(env.events, env.now)
    const data = structuredClone(this.data)
    const cache = data.caches[scope] ||= { nodes: {}, updatedAt: now }
    const targets = new Map(plan.targets.map(n => [n.key, n]))
    for (const { key, ip, at } of samples) {
      const rows = cache.nodes[key] ||= []
      let row = rows.find(c => c.ip === ip)
      if (!row) {
        row = { ip, firstSeen: now, sightings: 0 }
        rows.push(row)
      }
      if (row.epoch !== env.epoch || now - row.lastSeen >= day) {
        row.sightings = 0
        row.epoch = env.epoch
        row.sampleAt = null
      }
      if (row.sampleAt && at - row.sampleAt < targets.get(key).interval * 1000 - 2000) continue
      row.sightings++
      row.sampleAt = at
      row.lastSeen = now - Math.max(0, env.now - at)
      rows.sort((a, b) => Number(fresh(b, now)) - Number(fresh(a, now)) || b.lastSeen - a.lastSeen)
      rows.splice(5)
    }

    const pending = plan.targets.flatMap(n => (cache.nodes[n.key] || []).map(row => ({ n, row })))
      .filter(({ row }) => row.epoch === env.epoch && row.sightings >= 2 && isEntryAddress(row.ip)
        && recent(row.lastSeen, now) && (manual || (!fresh(row, now) && (!row.failedAt || now - row.failedAt >= 300000))))
      .sort((a, b) => (a.row.lastCheck || 0) - (b.row.lastCheck || 0))
    const next = budget && pending[0]
    if (next) {
      const { n, row } = next
      this.probing = true
      let verified
      try { verified = await this.probe(n.raw, row.ip) } catch { verified = false }
      const latest = this.subscription(sub.id)
      if (!latest?.enabled || latest.account !== sub.account || latest.activeSnapshotId !== sub.activeSnapshotId ||
          (await this.plan(latest)).digest !== plan.digest) return true
      const current = await this.inspect(sub, plan, true)
      if (this.scope(sub, current) !== scope || current.state !== 'installed') return true
      row.lastCheck = this.clock()
      if (verified) Object.assign(row, verified, { verifiedAt: row.lastCheck, failedAt: null })
      else row.failedAt = row.lastCheck
    }
    if (samples.length || next) {
      cache.updatedAt = this.clock()
      for (const key of Object.keys(cache.nodes)) if (!targets.has(key)) delete cache.nodes[key]
      const newest = Object.keys(data.caches).sort((a, b) => data.caches[b].updatedAt - data.caches[a].updatedAt)
      for (const key of newest.slice(16)) delete data.caches[key]
      await writeJson(this.file, data)
      this.data = data
    }
    return !!next
  }
}
