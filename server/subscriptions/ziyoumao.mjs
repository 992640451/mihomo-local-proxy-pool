import { randomUUID } from 'node:crypto'
import { DatabaseSync } from 'node:sqlite'
import { mkdtemp, readFile, rm, stat, writeFile } from 'node:fs/promises'
import { isIPv4 } from 'node:net'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { isZiyoumaoAddress, ziyoumaoDatabaseLimit, ziyoumaoSubscriptionHost } from '../../shared/ziyoumao.js'
import { isEntryAddress } from './entrySource.mjs'
import { findZiyoumaoDatabase } from './ziyoumaoPaths.mjs'
import { blockedIpv4 } from './fetcher.mjs'

// Machine-local, independently verified entry addresses. Only adjust the TCP
// destination of matching proxies in the generated config. Keep TLS SNI, the
// subscription snapshot, node identity and DNS for other traffic unchanged.
export async function applyZiyoumaoHosts(statePath, proxies) {
  const file = path.join(path.dirname(statePath), 'ziyoumao-hosts.json')
  let hosts
  try {
    hosts = JSON.parse(await readFile(file, 'utf8'))
  } catch (error) {
    if (error.code === 'ENOENT') return
    throw new Error('无法读取第三方代理软件入口配置 ziyoumao-hosts.json')
  }
  for (const proxy of proxies.values()) {
    if (proxy.type !== 'trojan' || !proxy.sni || !/^[a-z0-9-]+\.freecatnodles\.com$/i.test(proxy.server)) continue
    const address = hosts?.[proxy.server.toLowerCase()]
    if (isIPv4(address) && !blockedIpv4(address)) proxy.server = address
  }
}

export function clashAddress(raw) {
  if (!isZiyoumaoAddress(raw)) return null
  const url = new URL(raw)
  const tokens = url.searchParams.getAll('token')
  if (url.pathname !== '/api/v1/client/subscribe' || tokens.length !== 1 || !tokens[0].trim()) return null
  url.searchParams.set('flag', 'clash')
  url.hash = ''
  return url.href
}

// Only the installed client's local DB can supply a rotating IPv4 alias.
// Build a new address at the pinned provider origin; never contact the IP.
function localProfileAddress(raw) {
  if (!URL.canParse(raw)) return null
  const u = new URL(raw)
  if (u.protocol !== 'https:' || u.port || u.username || u.password || u.hash
      || !isEntryAddress(u.hostname) || u.pathname !== '/api/v1/client/subscribe'
      || u.searchParams.size !== 1) return null
  const token = u.searchParams.get('token')
  if (!/^[a-zA-Z0-9_-]{32}$/.test(token || '')) return null
  const pinned = new URL(u.pathname, 'https://' + ziyoumaoSubscriptionHost)
  pinned.searchParams.set('token', token)
  return clashAddress(pinned.href)
}

function readProfiles(filename, local = false) {
  const db = new DatabaseSync(filename, { readOnly: true })
  try {
    db.exec('PRAGMA trusted_schema=OFF; PRAGMA query_only=ON')
    if (!db.prepare("SELECT 1 FROM pragma_table_list WHERE schema='main' AND name='profiles' AND type='table'").get()) return []
    const rows = db.prepare("SELECT id, substr(label,1,100) AS label, url FROM profiles WHERE typeof(url)='text' AND length(url) BETWEEN 1 AND 4096 LIMIT 64").all()
    return rows.flatMap(({ id, label, url }) => {
      const address = clashAddress(url) || (local && localProfileAddress(url))
      if (!address) return []
      const name = String(label || '').trim()
      const safeName = name && !/https?:|token|@|自由猫|freecat|ziyoumao|[A-Za-z0-9_-]{24}/i.test(name) ? name.slice(0, 60) : '第三方代理软件'
      return [{ label: safeName + ' · ' + Number(id), url: address }]
    })
  } finally { db.close() }
}

export async function loadZiyoumaoProfiles(bytes, locate = findZiyoumaoDatabase) {
  if (!bytes) {
    const file = locate()
    if (!file) throw new Error('未检测到第三方代理软件数据库，请选择本机的 database.sqlite。')
    if ((await stat(file)).size > ziyoumaoDatabaseLimit) throw new Error('数据库超过 4 MB。')
    return readProfiles(file, true)
  }
  if (bytes.length > ziyoumaoDatabaseLimit || bytes.subarray(0, 16).toString() !== 'SQLite format 3\0') {
    throw new Error('请选择第三方代理软件的 database.sqlite 文件。')
  }
  // A manually selected copy lives only in the private temp directory (tmpfs in Docker).
  const dir = await mkdtemp(path.join(tmpdir(), 'ppm-ziyoumao-'))
  try {
    const file = path.join(dir, 'database.sqlite')
    await writeFile(file, bytes, { flag: 'wx', mode: 0o600 })
    return readProfiles(file)
  } finally { await rm(dir, { recursive: true, force: true }) }
}

// Keep the address out of the form and pin the selection even if the client
// changes accounts between preview and confirmation.
export function createProfileTickets() {
  const tickets = new Map()
  return {
    issue(owner, url) {
      if (tickets.size >= 128) tickets.delete(tickets.keys().next().value)
      const key = randomUUID()
      tickets.set(key, { owner, url })
      setTimeout(() => tickets.delete(key), 5 * 60_000).unref()
      return key
    },
    resolve(owner, key) {
      const ticket = tickets.get(key)
      return ticket?.owner === owner ? ticket?.url : null
    },
  }
}
