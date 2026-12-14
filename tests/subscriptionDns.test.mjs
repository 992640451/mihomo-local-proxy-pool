import assert from 'node:assert/strict'
import test from 'node:test'
import YAML from 'yaml'
import { subscriptionDns } from '../server/subscriptions/dns.mjs'

function build(policy, resolver) {
  const definitions = ['a', 'b', 'shared', 'shared', 'foreign'].map((name, id) => ({
    id, providerId: id < 3 ? 'first' : 'second', raw: { server: name + '.example.org' },
  }))
  const content = YAML.stringify({ dns: { enable: true, listen: ':53', 'nameserver-policy': policy } })
  const loaded = new Set(definitions.map(node => 'ppm-node-' + node.id))
  return subscriptionDns([{ id: 'first', content }], definitions, loaded, resolver)
}

test('scope to exclusive hosts, pin public addresses and reuse resolver lookups', async () => {
  let calls = 0
  const dns = await build({ '+.example.org': 'tcp://dns.example.org:8080' }, {
    async resolve4() { calls++; return ['10.0.0.1', '1.1.1.1'] },
  })
  assert.equal(calls, 1)
  assert.deepEqual(dns, {
    enable: true, ipv6: true, nameserver: ['system'],
    'nameserver-policy': { 'a.example.org': ['tcp://1.1.1.1:8080'], 'b.example.org': ['tcp://1.1.1.1:8080'] },
  })
})

test('ignore unsafe, unavailable and unrelated resolvers without enabling global DNS', async () => {
  const dns = await build({
    '*.example.org': ['tcp://127.0.0.1', 'tcp://169.254.169.254', 'tcp://1.1.1.1#proxy', 'tcp://bad.example.org'],
    'foreign.example.org': 'tcp://8.8.8.8',
  }, { async resolve4() { throw Error('unavailable') } })
  assert.equal(dns, undefined)
})
