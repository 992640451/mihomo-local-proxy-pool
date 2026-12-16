import test from 'node:test'
import assert from 'node:assert/strict'
import { proxyMark } from '../src/domain.js'

const jp = { id: 'j', country: '日本', code: 'JP' }
const us = { id: 'u', country: '美国', code: 'US' }

test('proxy markers distinguish adjacent ports and remain stable when switching nodes', () => {
  const jpMark = proxyMark({ port: 17900, node: jp })
  assert.deepEqual(jpMark, { region: '日本', code: 'JP', tone: 'blue', suffix: '00' })
  assert.equal(proxyMark({ port: '17900', node: us }).tone, jpMark.tone)
  const first = proxyMark({ port: 17901, node: us })
  const second = proxyMark({ port: 17902, node: us })
  assert.deepEqual([first.suffix, second.suffix], ['01', '02'])
  assert.notEqual(first.tone, second.tone)
  assert.notEqual(proxyMark({ port: 17891 }).tone, proxyMark({ port: 17991 }).tone)
})

test('a mixed pool uses the active node, with session precedence and neutral defaults', () => {
  const pool = { port: 17901, node: us, nodes: [us, jp] }
  assert.equal(proxyMark(pool).code, 'ZZ')
  assert.equal(proxyMark({ ...pool, activeNodeId: 'j' }).code, 'JP')
  assert.equal(proxyMark({ ...pool, activeNodeId: 'j', proxySession: { nodeId: 'u' } }).code, 'US')
  assert.equal(proxyMark({ ...pool, isGlobal: true }).code, 'ZZ')
  assert.equal(proxyMark({ port: 17901 }).code, 'ZZ')
})
