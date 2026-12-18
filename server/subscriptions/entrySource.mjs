import { execFile } from 'node:child_process'
import { createHash } from 'node:crypto'
import { DatabaseSync } from 'node:sqlite'
import { isIPv4 } from 'node:net'
import { promisify } from 'node:util'
import { isZiyoumaoAddress, ziyoumaoSubscriptionHost } from '../../shared/ziyoumao.js'
import { findZiyoumaoDatabase } from './ziyoumaoPaths.mjs'
import { blockedIpv4 } from './fetcher.mjs'

const runFile = promisify(execFile)
const digest = value => createHash('sha256').update(value).digest('hex')

export function entryAccount(url) {
  if (!isZiyoumaoAddress(url)) return null
  const parsed = new URL(url)
  const tokens = parsed.searchParams.getAll('token')
  if (tokens.length !== 1 || !tokens[0].trim() || tokens[0] === '***' || parsed.pathname !== '/api/v1/client/subscribe') return null
  return digest(parsed.origin + '/' + tokens[0])
}

export function isEntryAddress(value) {
  return typeof value === 'string' && isIPv4(value) && !blockedIpv4(value)
    && !/^(192\.0\.(0|2)\.|192\.88\.99\.|198\.51\.100\.|203\.0\.113\.)/.test(value)
}

export function isEntryNode(raw) {
  return raw?.type === 'trojan' && !!raw.sni && /^[a-z0-9-]+\.freecatnodles\.com$/i.test(raw.server)
}

// The desktop client may persist a rotating IPv4 address instead of the
// subscription host. Normalize only for matching a local profile to an
// existing account. Never use this alias for imports, downloads or routing.
export function clientProfileAccount(raw) {
  if (!URL.canParse(raw)) return null
  const url = new URL(raw)
  if (isEntryAddress(url.hostname)) url.hostname = ziyoumaoSubscriptionHost
  return entryAccount(url)
}

// Only opaque identifiers cross the bridge. Do not choose the first profile
// or the first open connection when more than one is plausible.
export function readClientSelection(file = findZiyoumaoDatabase()) {
  if (!file) return null
  const db = new DatabaseSync(file, { readOnly: true })
  try {
    db.exec('PRAGMA trusted_schema=OFF; PRAGMA query_only=ON')
    const rows = db.prepare('SELECT url, selected_map FROM profiles WHERE url IS NOT NULL LIMIT 64').all()
    const selections = []
    for (const row of rows) {
      const account = clientProfileAccount(row.url)
      if (!account) continue
      const names = [...new Set(Object.values(JSON.parse(row.selected_map || '{}')).filter(v => typeof v === 'string' && v))]
      if (names.length) selections.push({ account, names: names.map(digest) })
    }
    return selections.length === 1 ? selections[0] : null
  } finally { db.close() }
}

export function matchSelection(nodes, selection) {
  const matches = nodes.filter(n => typeof n.raw.name === 'string' && selection.names.includes(digest(n.raw.name)))
  return matches.length === 1 ? matches[0] : null
}

async function windowsConnections(port) {
  // The script and process name are fixed. The port is a validated integer.
  const script = `
    $ErrorActionPreference = 'Stop'
    $core = @(Get-Process -Name ziyoumaoCore -ErrorAction SilentlyContinue)
    if ($core.Count -ne 1) { exit 0 }
    Get-NetTCPConnection -State Established -OwningProcess $core[0].Id -RemotePort ${port} -ErrorAction SilentlyContinue |
      Select-Object -ExpandProperty RemoteAddress -Unique
    exit 0`
  const { stdout } = await runFile('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', script],
    { windowsHide: true, timeout: 9000, maxBuffer: 8192 })
  return stdout.trim().split(/\s+/).filter(Boolean)
}

export function localEntrySource({ select = readClientSelection, connections = windowsConnections } = {}) {
  return {
    selection: async () => select(),
    async address({ account, name, port }) {
      if (!Number.isInteger(port) || port < 1024 || port > 65535) return null
      function matches() {
        const current = select()
        return current?.account === account && current?.names.includes(name)
      }
      if (!matches()) return null
      const addresses = [...new Set(await connections(port))]
      return addresses.length === 1 && isEntryAddress(addresses[0]) && matches() ? addresses[0] : null
    },
  }
}

export function entryQuery(account, raw) {
  return { account, name: digest(raw.name), port: Number(raw.port) }
}
