import { spawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { readFileSync, lstatSync } from 'node:fs'
import { hostname, homedir, networkInterfaces } from 'node:os'
import path from 'node:path'
import { createInterface } from 'node:readline'
import { DatabaseSync } from 'node:sqlite'
import { clientProfileAccount } from './entrySource.mjs'
import { findZiyoumaoDatabase } from './ziyoumaoPaths.mjs'
import { hash, maxTargets, scriptHash } from './entryPlan.mjs'

const digest = /^[a-f0-9]{64}$/
function readSmall(file) {
  const stat = lstatSync(file)
  if (!stat.isFile() || stat.size > 1024 * 1024) throw new Error('Invalid client data')
  return readFileSync(file, 'utf8')
}

export function watchProfile(account, locate = findZiyoumaoDatabase) {
  const file = locate()
  if (!file) return { state: 'missing' }
  const dir = path.dirname(file)
  const settings = JSON.parse(readSmall(path.join(dir, 'shared_preferences.json')))['flutter.config']
  const profile = (typeof settings === 'string' ? JSON.parse(settings) : settings)?.currentProfileId
  if (typeof profile === 'number' && !Number.isSafeInteger(profile)) return { state: 'unmatched' }
  const db = new DatabaseSync(file, { readOnly: true })
  try {
    db.exec('PRAGMA trusted_schema=OFF; PRAGMA query_only=ON')
    const rows = db.prepare('SELECT url, overwrite_type, cast(script_id AS TEXT) script FROM profiles WHERE cast(id AS TEXT)=?').all(String(profile))
    if (rows.length !== 1 || clientProfileAccount(rows[0].url) !== account) return { state: 'unmatched' }
    const device = hash(JSON.stringify([hostname(), homedir(), file, profile]))
    const ips = Object.values(networkInterfaces()).flat().filter(n => !n.internal && n.family === 'IPv4')
    const network = hash(JSON.stringify(ips.map(n => [n.address, n.mac]).sort()))
    const { script, overwrite_type: type } = rows[0]
    if (type === 'standard' && !script) return { device, network, state: 'install' }
    if (type !== 'script' || !/^\d+$/.test(script)) return { device, network, state: 'conflict' }
    const code = readSmall(path.join(dir, 'scripts', script + '.js'))
    return { device, network, state: code.startsWith('// PPM entry observation v1') ? 'outdated' : 'conflict',
      applied: scriptHash(code) }
  } finally { db.close() }
}

export function startWindowsSampler(ports, line, failed) {
  const program = readFileSync(new URL('./entrySampler.ps1', import.meta.url), 'utf8')
  const child = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', program], {
    windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'],
    env: { ...process.env, PPM_SAMPLER_PARENT: String(process.pid), PPM_SAMPLER_PORTS: ports.join(',') },
  })
  const reader = createInterface({ input: child.stdout })
  reader.on('line', line)
  child.once('error', failed)
  child.once('exit', failed)
  return () => {
    reader.close()
    if (child.exitCode == null) child.kill()
  }
}

// Only a matching, locally applied script can lease the sampler. The bridge has
// no endpoint for writing client settings, accepting scripts or executing commands.
export class EntryCollector {
  constructor(profile = watchProfile, launch = startWindowsSampler) {
    this.profile = profile
    this.launch = launch
  }

  close() {
    clearTimeout(this.lease)
    const old = this.session
    this.session = null
    old?.stop?.()
  }

  sample(session, line) {
    if (this.session !== session) return
    const [timestamp, owner, start, state, sockets = ''] = line.split(' ')
    const at = Number(timestamp)
    if (!Number.isSafeInteger(at) || !state) return
    const identity = [owner, start, state].join('-')
    const reset = identity !== session.identity || at - session.last > 5000 || at < session.last
    if (reset) {
      session.epoch = randomUUID()
      session.events = []
      session.identity = identity
    }
    session.last = at
    session.state = state
    const current = new Set(sockets.split(',').filter(Boolean))
    if (!reset && state === 'watching') {
      for (const socket of current) {
        if (session.previous.has(socket)) continue
        const [, port, ip] = socket.split(':')
        if (session.ports.includes(Number(port))) session.events.push({ at, port: Number(port), ip })
      }
    }
    session.previous = current
    if (session.events.length > 128) {
      session.events = []
      session.epoch = randomUUID()
    }
  }

  poll({ account, digest: expected, ports, checkOnly = false }) {
    if (!digest.test(account) || !digest.test(expected) || !Array.isArray(ports) || !ports.length ||
        ports.length > maxTargets || !ports.every(p => Number.isInteger(p) && p >= 1024 && p <= 65535)) {
      throw new Error('Invalid observer request')
    }
    const now = Date.now()
    let profile
    try { profile = this.profile(account) }
    catch { profile = { state: 'unreadable' } }
    const { device, network } = profile
    const base = { version: 1, device, network, now }
    if (checkOnly || profile.applied !== expected || !device || !network) {
      if (!checkOnly && this.session?.account === account) this.close()
      return { ...base, state: profile.applied === expected ? 'installed' : profile.state }
    }
    const id = hash(JSON.stringify([device, network, account, expected, ports]))
    if (this.session?.id !== id || now - this.session.last > 8000) {
      this.close()
      const s = { id, account, ports, state: 'starting', events: [], last: now, epoch: randomUUID() }
      this.session = s
      s.stop = this.launch(ports, line => this.sample(s, line), () => {
        if (s === this.session) { s.state = 'samplerError'; s.events = [] }
      })
    }
    clearTimeout(this.lease)
    this.lease = setTimeout(() => this.close(), 30000)
    this.lease.unref()
    const { state, events, epoch } = this.session
    return { ...base, state, epoch, events: events.splice(0) }
  }
}
