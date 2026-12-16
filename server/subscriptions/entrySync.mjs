import path from 'node:path'
import { readJson, writeJson } from '../updates/files.mjs'
import { entryAccount, entryQuery, isEntryAddress, isEntryNode, matchSelection } from './entrySource.mjs'
import { probeEntry } from './entryProbe.mjs'

const MINUTE = 60_000
const MAX_STANDBY_AGE = 24 * 60 * MINUTE
const CHECK_FAILED = '入口验证未通过，继续保留原配置。'
const RETAIN = '暂未识别到唯一连接，继续使用现有配置。'
const mask = ip => ip ? ip.split('.').slice(0, 2).join('.') + '.*.*' : ''

// One local cache per deployment, partitioned by a digest of the subscription
// credential. It is excluded from portable configuration exports.
export class EntrySync {
  constructor({ directory, store, source, probe = probeEntry, commit, activeNodes, checkLive, gate, audit, clock = Date.now }) {
    Object.assign(this, { directory, store, source, probe, commit, activeNodes, checkLive, gate, audit, clock })
    this.file = path.join(directory, 'entry-sync.json')
    this.accounts = {}
    this.statuses = new Map()
    this.lastStandbyCheck = new Map()
    this.running = null
    this.timer = null
  }

  subscriptions() {
    return this.store.list({ secrets: true }).flatMap(({ id, url, enabled, activeSnapshotId }) => {
      const account = entryAccount(url)
      return account ? [{ id, account, enabled, activeSnapshotId }] : []
    })
  }

  async initialize() {
    const saved = await readJson(this.file).catch(() => null)
    if (saved?.version === 1 && saved.accounts && typeof saved.accounts === 'object') {
      for (const [key, account] of Object.entries(saved.accounts)) {
        if (/^[a-f0-9]{64}$/.test(key) && account?.hosts && typeof account.hosts === 'object') {
          this.accounts[key] = account
        }
      }
      return
    }
    const legacy = await readJson(path.join(this.directory, 'ziyoumao-hosts.json')).catch(() => null)
    if (!legacy) return
    const subscriptions = this.subscriptions()
    const definitions = this.store.definitions({ includeDisabled: true })
    for (const [host, address] of Object.entries(legacy)) {
      if (!isEntryAddress(address)) continue
      const owners = subscriptions.filter(s => definitions.some(n =>
        n.providerId === s.id && isEntryNode(n.raw) && n.raw.server.toLowerCase() === host))
      if (owners.length !== 1) continue
      const cache = this.accounts[owners[0].account] ??= { enabled: true, hosts: {} }
      cache.hosts[host] = { address, verifiedAt: null }
    }
    // A read-only volume should not prevent startup or discard the old mapping.
    await this.save(this.accounts).catch(() => console.warn('未能保存本机入口缓存，将继续使用旧配置。'))
  }

  save(accounts) { return writeJson(this.file, { version: 1, accounts }) }

  apply(definitions, proxies) {
    const keys = new Map(this.subscriptions().map(s => [s.id, s.account]))
    for (const { id, providerId, raw } of definitions) {
      if (!isEntryNode(raw)) continue
      const proxy = proxies.get('ppm-node-' + id)
      const address = this.accounts[keys.get(providerId)]?.hosts?.[raw.server.toLowerCase()]?.address
      if (proxy && isEntryAddress(address)) proxy.server = address
    }
  }

  nodes(id) {
    return this.store.definitions().filter(n => n.providerId === id && isEntryNode(n.raw))
  }

  status(id) {
    const sub = this.subscriptions().find(s => s.id === id)
    if (!sub) return null
    const cache = this.accounts[sub.account]
    const hosts = new Map()
    for (const { raw } of this.nodes(id)) {
      const key = raw.server.toLowerCase()
      hosts.set(key, (hosts.get(key) || 0) + 1)
    }
    const details = [...hosts].map(([host, count]) => {
      const entry = cache?.hosts[host]
      return { host, count, address: isEntryAddress(entry?.address) ? mask(entry.address) : '',
        verifiedAt: entry?.verifiedAt || null, standby: this.hasStandby(entry) }
    })
    return { enabled: cache?.enabled !== false, supported: !!this.source, busy: !!this.running,
      details, ...this.statuses.get(sub.account) }
  }

  async setEnabled(id, enabled) {
    const sub = this.subscriptions().find(s => s.id === id)
    if (!sub || this.running) throw new Error('请在同步完成后重试。')
    const next = structuredClone(this.accounts)
    next[sub.account] = { ...next[sub.account], hosts: next[sub.account]?.hosts || {}, enabled }
    this.running = this.save(next).then(() => { this.accounts = next }).finally(() => { this.running = null })
    await this.running
    return this.status(id)
  }

  start() {
    if (this.timer || !this.source) return
    this.timer = setInterval(() => this.request(), MINUTE)
    this.timer.unref()
    this.request()
  }
  async stop() {
    clearInterval(this.timer)
    this.timer = null
    await this.running
  }

  request(id, reason = 'timer') {
    if (this.running) return this.running
    const manual = reason === 'manual'
    this.running = this.gate.runMutation(async () => {
      const subs = this.subscriptions().filter(s => s.enabled && (!id || id === s.id)
        && (manual || this.accounts[s.account]?.enabled !== false))
      if (!subs.length) return
      for (const sub of subs) {
        let message
        try { message = await this.scan(sub, reason) }
        catch {
          message = '同步未完成，请检查本机桥接和内核状态。'
        }
        this.statuses.set(sub.account, { message, checkedAt: this.clock() })
      }
    }).catch(() => {}).finally(() => { this.running = null })
    return this.running
  }

  hasStandby(entry) {
    return isEntryAddress(entry?.standby) && this.clock() - entry.standbyAt <= MAX_STANDBY_AGE
  }

  async scan(sub, reason) {
    const nodes = this.nodes(sub.id)
    const hosts = this.accounts[sub.account]?.hosts || {}
    const selection = await this.source?.selection()
    if (selection && selection.account !== sub.account) return '客户端账号与订阅不匹配，已跳过。'
    const selected = selection && matchSelection(nodes, selection)
    if (selection && !selected) return '无法唯一匹配当前节点，请核对订阅。'
    const query = selected && entryQuery(sub.account, selected.raw)
    const observed = selected && await this.source.address(query)
    const host = selected?.raw.server.toLowerCase()
    const standby = hosts[host]
    const knownStandby = this.hasStandby(standby) && standby.standby === observed
    if (isEntryAddress(observed) && observed !== hosts[host]?.address && !knownStandby) {
      // Reject a transient connection or a node switch before starting the probe.
      if (observed !== await this.source.address(query)) return RETAIN
      if (!await this.probe(selected.raw, observed)) return CHECK_FAILED
      if (observed !== await this.source.address(query)) return RETAIN
      return this.promote(sub, selected, observed)
    }
    const last = this.lastStandbyCheck.get(sub.account) ?? -Infinity
    const due = Object.values(hosts).some(entry => this.hasStandby(entry)) && this.clock() - last >= 5 * MINUTE
    if (reason !== 'timer' || due) {
      this.lastStandbyCheck.set(sub.account, this.clock())
      const active = await this.activeNodes()
      const bound = nodes.filter(n => active.has(n.id))
      for (const node of bound) {
        const entry = hosts[node.raw.server.toLowerCase()]
        if (!this.hasStandby(entry) || await this.checkLive(node.id)) continue
        if (await this.probe(node.raw, entry.standby)) return this.promote(sub, node, entry.standby)
      }
      if (reason === 'manual') {
        const node = selected && hosts[host]?.address ? selected : bound.find(n => hosts[n.raw.server.toLowerCase()]?.address)
        if (node) {
          const entry = hosts[node.raw.server.toLowerCase()]
          if (!await this.probe(node.raw, entry.address)) return CHECK_FAILED
          await this.record(sub, node.raw.server.toLowerCase(), { ...entry, verifiedAt: this.clock() })
          return observed ? '当前入口已验证，无需更换。' : '未发现新连接，已独立验证可用缓存。'
        }
      }
    }
    if (knownStandby) return '备用地址已验证，保留现有入口。'
    if (!observed && !Object.keys(hosts).length) return '请在本机客户端连接目标节点并产生流量，再点击立即同步。'
    return observed ? '客户端入口与本机缓存一致。' : RETAIN
  }

  async record(sub, host, entry) {
    const next = structuredClone(this.accounts)
    const cache = next[sub.account] ??= { enabled: true, hosts: {} }
    cache.hosts[host] = entry
    await this.save(next)
    this.accounts = next
  }

  async promote(sub, selected, address) {
    const host = selected.raw.server.toLowerCase()
    const current = this.accounts[sub.account]?.hosts[host]
    const active = await this.activeNodes()
    const matching = this.store.definitions({ includeOrphaned: true, includeDisabled: true }).filter(n =>
      n.providerId === sub.id && isEntryNode(n.raw) && n.raw.server.toLowerCase() === host)
    const affected = matching.filter(n => active.has(n.id))
    // If any live route is healthy, preserve it and retain the candidate for
    // subsequent failures. A new address must work for every affected binding.
    for (const node of affected) {
      if (await this.checkLive(node.id) || await this.checkLive(node.id)) {
        this.lastStandbyCheck.set(sub.account, this.clock())
        await this.record(sub, host, { ...current, standby: address, standbyAt: this.clock() })
        return '现有入口正常，已保存验证通过的备用地址。'
      }
      if (node.id !== selected.id && !await this.probe(node.raw, address)) return CHECK_FAILED
    }
    const before = this.accounts
    const now = this.clock()
    try {
      await this.commit(async synchronize => {
        const latest = this.subscriptions().find(item => item.id === sub.id)
        if (!latest?.enabled || latest.account !== sub.account || latest.activeSnapshotId !== sub.activeSnapshotId) throw new Error('stale subscription')
        const live = await this.activeNodes()
        if (live.size !== active.size || [...live].some(id => !active.has(id))) throw new Error('stale listeners')
        const next = structuredClone(before)
        const cache = next[sub.account] ??= { enabled: true, hosts: {} }
        cache.hosts[host] = { address, verifiedAt: now }
        if (affected.length) {
          const nodeIds = matching.filter(n => n.active !== false || active.has(n.id)).map(n => n.id)
          await synchronize({ nodeIds, address })
          for (const node of affected) {
            if (!await this.checkLive(node.id)) throw new Error('post-check failed')
          }
        }
        await this.save(next)
        this.accounts = next
      })
    } catch (error) {
      this.audit?.record({ action: 'entry.sync', outcome: 'failure', targetType: 'subscription', targetId: sub.id, message: '入口变更未完成，请检查原配置。' })
      return error.message.includes('回滚失败') ? '回滚未完成，请立即检查内核。' : '入口变更未生效，已保留原配置。'
    }
    this.audit?.record({ action: 'entry.sync', targetType: 'subscription', targetId: sub.id, message: '已验证并保存本机入口。' })
    return affected.length ? '已更新并复测代理入口。' : '已保存入口，下次加载节点时使用。'
  }
}
