import assert from 'node:assert/strict'
import { readFileSync, writeFileSync } from 'node:fs'

// Apply only to the pinned release during the Docker build, never to the host checkout.
function patch(file, edits) {
  const path = 'server/subscriptions/' + file
  let source = readFileSync(path, 'utf8')
  for (const [before, after] of edits) {
    assert.equal(source.split(before).length, 2, file + ': unexpected source for ' + before)
    source = source.replace(before, () => after)
  }
  writeFileSync(path, source)
}

patch('ziyoumao.mjs', [
  ['isZiyoumaoAddress, ziyoumaoDatabaseLimit', 'isZiyoumaoAddress, ziyoumaoDatabaseLimit, ziyoumaoSubscriptionHost'],
  ['import { findZiyoumaoDatabase }', "import { isEntryAddress } from './entrySource.mjs'\nimport { findZiyoumaoDatabase }"],
  ['function readProfiles(filename) {', `// Only the installed client's local DB can supply a rotating IPv4 alias.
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

function readProfiles(filename, local = false) {`],
  ['const address = clashAddress(url)', 'const address = clashAddress(url) || (local && localProfileAddress(url))'],
  ['    return readProfiles(file)\n  }\n  if (bytes.length', '    return readProfiles(file, true)\n  }\n  if (bytes.length'],
])

patch('store.mjs', [
  ["import { isZiyoumaoAddress } from '../../shared/ziyoumao.js'\n", ''],
  ["name: !secrets && row.name === '自由猫' && isZiyoumaoAddress(url) ? '第三方代理软件' : row.name,", 'name: row.name,'],
])
