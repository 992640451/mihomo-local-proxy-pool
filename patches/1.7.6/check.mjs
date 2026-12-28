import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { DatabaseSync } from 'node:sqlite'
import { loadZiyoumaoProfiles } from './server/subscriptions/ziyoumao.mjs'
import { SubscriptionStore } from './server/subscriptions/store.mjs'
import { SubscriptionService } from './server/subscriptions/service.mjs'
import { ziyoumaoSubscriptionHost as host } from './shared/ziyoumao.js'

// The build runs offline, with a disposable tmpfs and synthetic data only.
const file = '/tmp/test-profiles.sqlite'
const db = new DatabaseSync(file)
db.exec('CREATE TABLE profiles(id INTEGER PRIMARY KEY, label TEXT, url TEXT)')
const token = 'a'.repeat(32)
const alias = 'https://8.8.8.8/api/v1/client/subscribe?token=' + token
const canonical = alias.replace('8.8.8.8', host)
const insert = db.prepare('INSERT INTO profiles(url) VALUES (?)')
for (const url of [
  alias, canonical, alias.replace('8.8.8.8', '127.0.0.1'), alias.replace('https', 'http'),
  alias + '&token=b', alias.replace('8.8.8.8', 'example.org'), alias.replace('8.8.8.8', '8.8.8.8:8443'),
  alias.replace('subscribe', 'other'), alias.slice(0, -1),
]) insert.run(url)
db.close()
const expected = canonical + '&flag=clash'
const local = await loadZiyoumaoProfiles(null, () => file)
assert.deepEqual(local.map(p => p.url), [expected, expected])
const manual = await loadZiyoumaoProfiles(readFileSync(file))
assert.deepEqual(manual.map(p => p.url), [expected])
assert.match(manual[0].label, / · 2$/)

const store = new SubscriptionStore({ masterKey: 'subscription-name-test-only' })
const service = new SubscriptionService({ store })
const id = store.insertSubscription({ name: '第三方代理软件', sourceType: 'url', url: expected })
for (const name of ['自由猫', '另一名称']) {
  assert.equal((await service.update(id, { name })).name, name)
  const [listed] = service.list()
  assert.equal(listed.name, name)
  assert(!listed.url.includes(token))
}
await assert.rejects(service.update(id, { name: '   ' }), /订阅名称不能为空/)
console.log('PASS: local profiles, manual upload, subscription names and URL masking')
