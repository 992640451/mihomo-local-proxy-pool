import { flagCode, regionCode, regionEmoji, regionName, regions } from '../../shared/regions.js'

const aliases = {
  AU: ['澳洲'], AE: ['迪拜', '杜拜', '阿聯酋', 'UAE'], HK: ['香港', '中国香港', '中國香港', 'Hong Kong'],
  MO: ['澳门', '澳門', '中国澳门', '中國澳門', 'Macao', 'Macau'],
  TW: ['台湾', '台灣', '臺灣', '中国台湾', '中國台灣', '中國臺灣'],
  CN: ['中国大陆', '中國大陸', '大陆', 'Mainland China'],
  US: ['美国', '美國', '美利坚合众国', 'USA', 'United States of America'],
  GB: ['英国', '英國', 'Britain', 'Great Britain'], KR: ['南韩', '南韓', 'South Korea'],
  TR: ['Turkey'], CZ: ['Czech Republic'], VN: ['Viet Nam'], NZ: ['纽西兰'],
  RU: ['Russian Federation'], EU: ['欧盟', '歐盟'],
  CD: ['刚果民主共和国', 'DR Congo'], CG: ['刚果共和国'],
}

// Match full names before short codes. Provider prefixes such as GG are also
// valid region codes, and a short name can occur inside a longer one.
const labels = new Map()
const normalize = text => text.normalize('NFKC').toLowerCase()
for (const locale of ['zh-CN', 'zh-Hant', 'en']) {
  const display = new Intl.DisplayNames([locale], { type: 'region', fallback: 'none' })
  for (const code of regions) {
    const text = display.of(code)
    if (text) labels.set(normalize(text), code)
  }
}
for (const code of regions) {
  labels.set(normalize(regionName(code)), code)
  for (const alias of aliases[code] || []) labels.set(normalize(alias), code)
}
const longestFirst = [...labels.keys()].sort((a, b) => b.length - a.length)
const isLetter = char => /[a-z]/i.test(char)

function namedRegion(text) {
  for (const name of longestFirst) {
    const index = text.indexOf(name)
    if (index < 0) continue
    if (isLetter(name[0]) && (isLetter(text[index - 1] || '') || isLetter(text[index + name.length] || ''))) continue
    return labels.get(name)
  }
  return 'ZZ'
}

function regionFromLabel(text) {
  // Providers sometimes use the same emoji for multiple regions, or an
  // incorrect regional indicator. Prefer the explicitly named destination.
  const named = namedRegion(text.toLowerCase())
  if (named !== 'ZZ') return named
  const flag = flagCode(text)
  if (flag !== 'ZZ') return flag
  if (/剩余流量|剩餘流量|套餐到期|流量重置/i.test(text)) return 'ZZ'
  const label = text.replace(/\d\s*(?:[KMGT]i?B|[KMGT]bps)\b/gi, ' ')
  // Accept a standalone code, a numbered prefix, or a delimited uppercase
  // tag. Do not read two letters from a hostname, protocol or ordinary word.
  const compact = label.match(/^([a-z]{2})(?:[ _-]?\d+)?$/i)
  if (compact) return regionCode(compact[1])
  const bracketed = label.match(/[\[(【]([a-z]{2})[\])】]/i)
  if (bracketed) return regionCode(bracketed[1])
  for (const match of label.matchAll(/(?:^|[\s|_-])([A-Z]{2})(?=$|[\s\d|_-])/g)) {
    const code = regionCode(match[1])
    if (code !== 'ZZ') return code
  }
  return 'ZZ'
}

export function classifyCountry(name) {
  const code = regionFromLabel(String(name ?? '').normalize('NFKC').trim())
  return { country: regionName(code), code, flag: regionEmoji(code) }
}
