// ISO 3166-1 alpha-2, kept explicit to exclude retired codes and ICU macroregions.
export const isoRegions = `
AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ
BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ
CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ
DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR
GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY
HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP
KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY
MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT MU MV MW MX MY MZ
NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY
QA RE RO RS RU RW SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ
TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ UA UG UM US UY UZ
VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW
`.trim().split(/\s+/)

export const regions = [...isoRegions, 'AC', 'CP', 'CQ', 'DG', 'EA', 'EU', 'IC', 'TA', 'UN', 'XK']
const supported = new Set(regions)
const names = new Intl.DisplayNames(['zh-CN'], { type: 'region' })
const shortNames = { HK: '香港', MO: '澳门', ID: '印尼', AE: '阿联酋', CQ: '萨克岛' }

export function regionCode(value) {
  const code = String(value ?? '').trim().toUpperCase()
  if (code === 'UK') return 'GB'
  return supported.has(code) ? code : 'ZZ'
}

export function regionName(code) {
  if (!supported.has(code)) return '其他'
  return shortNames[code] ?? names.of(code)
}

const indicatorOffset = 0x1f1e6 - 65
export function regionEmoji(code) {
  if (!supported.has(code)) return '🌐'
  return String.fromCodePoint(...Array.from(code, c => c.charCodeAt(0) + indicatorOffset))
}

export function flagCode(text) {
  const pair = text?.match(/\p{Regional_Indicator}{2}/u)?.[0]
  if (!pair) return 'ZZ'
  return regionCode(String.fromCharCode(...Array.from(pair, c => c.codePointAt(0) - indicatorOffset)))
}
