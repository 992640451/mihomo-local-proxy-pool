import assert from 'node:assert/strict'
import { readFile, readdir } from 'node:fs/promises'
import test from 'node:test'
import { classifyCountry, buildNativeCatalog } from '../server/subscriptionCatalog.mjs'
import { isoRegions, regions, regionCode, regionEmoji, regionName } from '../shared/regions.js'
import { proxyMark } from '../src/domain.js'

test('every supported region has one local square SVG and no external resources', async () => {
  const folder = new URL('../src/assets/round-flags/', import.meta.url)
  assert.equal(new Set(isoRegions).size, 249)
  assert.equal(new Set(regions).size, 259)
  const files = (await readdir(folder)).filter(file => file.endsWith('.svg'))
  assert.deepEqual(files.sort(), regions.map(code => code.toLowerCase() + '.svg').sort())
  for (const file of files) {
    const svg = await readFile(new URL(file, folder), 'utf8')
    assert.match(svg, /<svg[^>]+viewBox="0 0 (\d+) \1"/, file)
    assert.doesNotMatch(svg, /<script|<foreignObject|<image|\bhref="(?!#)|url\((?!#)/i, file)
  }
})

test('country names, codes and flag emoji map to the same region and proxy icon', () => {
  const english = new Intl.DisplayNames(['en'], { type: 'region' })
  for (const code of regions) {
    const country = regionName(code)
    const flag = regionEmoji(code)
    for (const label of [country, english.of(code), code, code.toLowerCase(), '[' + code + '] 01', flag]) {
      const node = classifyCountry(label)
      assert.deepEqual(node, { country, code, flag }, label)
      assert.equal(proxyMark({ port: 17900, node }).code, code)
    }
  }
})

test('explicit destinations take precedence over provider prefixes, shorter names and misleading emoji', () => {
  for (const [label, expected] of [
    ['🇨🇳 台湾Y1 | IEPL', 'TW'], ['🇺🇲 美国Y2', 'US'], ['GG新加坡2-5', 'SG'],
    ['🇮🇩 LN印度尼西亚1-1', 'ID'], ['印度 01', 'IN'], ['中国澳门', 'MO'],
    ['🇲🇴 澳門限速', 'MO'], ['Taiwan', 'TW'], ['臺灣', 'TW'], ['🇦🇷 阿根廷', 'AR'],
    ['乌克兰 01', 'UA'], ['瑞典专线', 'SE'], ['迪拜 01', 'AE'], ['阿联酋', 'AE'],
    ['澳洲', 'AU'], ['[hk] 01', 'HK'], ['UK-01', 'GB'], ['us01', 'US'],
    ['Guinea-Bissau', 'GW'], ['Papua New Guinea', 'PG'], ['Niger', 'NE'], ['Nigeria', 'NG'],
    ['剩余流量：123 GB', 'ZZ'], ['100 GB', 'ZZ'], ['本月流量 20 GB', 'ZZ'],
    ['HTTPS DIRECT', 'ZZ'], ['not-a-region', 'ZZ'], ['未识别', 'ZZ'],
  ]) assert.equal(classifyCountry(label).code, expected, label)
  assert.equal(classifyCountry('迪拜').country, '阿联酋')
})

test('catalog preserves source identity and mixed pools follow the current session', () => {
  const defs = ['🇲🇴 澳门', 'Sweden', '🇦🇷'].map((name, i) => ({ id: String(i), providerId: 's', raw: { name } }))
  const { nodes } = buildNativeCatalog([{ id: 's', name: 'demo', enabled: true }], defs)
  assert.deepEqual(nodes.map(node => node.name), defs.map(node => node.raw.name))
  const pool = { port: 17902, nodes }
  assert.equal(proxyMark(pool).code, 'ZZ')
  assert.equal(proxyMark({ ...pool, activeNodeId: '0' }).code, 'MO')
  assert.equal(proxyMark({ ...pool, activeNodeId: '0', proxySession: { nodeId: '1' } }).code, 'SE')
  assert.equal(proxyMark({ ...pool, isGlobal: true, activeNodeId: '2' }).code, 'ZZ')
  assert.equal(proxyMark({ port: 17900, nodes: [{ code: 'uk' }, { code: 'GB' }] }).code, 'GB')
  assert.equal(regionCode('../us'), 'ZZ')
  assert.equal(regionCode(null), 'ZZ')
})
