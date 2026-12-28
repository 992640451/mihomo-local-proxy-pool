import { createHash } from 'node:crypto'
import { isEntryNode } from './entrySource.mjs'

export const hash = text => createHash('sha256').update(text).digest('hex')
export const scriptHash = text => hash(text.replace(/^\uFEFF/, '').replace(/\r\n/g, '\n').trim())
export const maxTargets = 24
const cycles = {
  balanced: [60, 75, 105, 135, 165, 195],
  fast: [15, 21, 27, 33, 39, 51],
  quiet: [180, 225, 315, 405, 495, 585],
}

export function preferences(value) {
  if (!Object.hasOwn(cycles, value?.speed) || typeof value.enabled !== 'boolean' ||
      !Array.isArray(value.extra) || value.extra.length > maxTargets ||
      !value.extra.every(id => typeof id === 'string' && id.length <= 128)) throw new Error('测速设置无效')
  return { enabled: value.enabled, speed: value.speed, extra: [...new Set(value.extra)] }
}

// This function is also embedded verbatim in the client-side script.
function comparable(name) {
  return String(name || '').replace(/[\uD83C][\uDDE6-\uDDFF]/g, '').replace(/[\s\uFE0F]/g, '')
    .replace(/[－–—]/g, '-').replace(/｜/g, '|')
}

function addGroups(config, plan, prefix) {
  const nodes = config.proxies
  const groups = config['proxy-groups']
  if (!Array.isArray(nodes) || !Array.isArray(groups)) return config
  const extra = plan.map(([key, interval], index) => {
    const found = nodes.filter(p => comparable(p.name) === key)
    const name = prefix + (index + 1)
    if (found.length !== 1 || groups.concat(nodes).some(item => item.name === name)) return null
    return { name, type: 'url-test', proxies: [found[0].name], interval, lazy: false, hidden: true,
      url: 'https://www.gstatic.com/generate_204' }
  })
  // A client refresh can rename a node before the manager sees the new subscription.
  // Leave the entire profile untouched if any target no longer matches.
  if (extra.some(group => !group)) return config
  return Object.assign({}, config, { 'proxy-groups': groups.concat(extra) })
}

export function buildPlan(definitions, ports, settings) {
  const options = preferences(settings)
  const bindings = new Map()
  for (const [port, item] of Object.entries(ports)) {
    if (item.enabled === false) continue
    for (const id of item.nodeIds) {
      if (!bindings.has(id)) bindings.set(id, [])
      bindings.get(id).push(Number(port))
    }
  }
  const nodes = definitions.filter(({ raw }) => isEntryNode(raw) && (!raw.network || raw.network === 'tcp')
    && typeof raw.name === 'string' && Number.isInteger(Number(raw.port)) && raw.port >= 1024 && raw.port <= 65535)
    .map(({ id, raw }) => ({ id, raw, name: raw.name, port: Number(raw.port), bindings: bindings.get(id) || [],
      key: hash(JSON.stringify([id, raw])), match: comparable(raw.name) }))
    .sort((a, b) => a.id.localeCompare(b.id, 'en'))
  const targets = nodes.filter(n => n.bindings.length || options.extra.includes(n.id))
  const counts = new Map()
  let issue = ''
  if (options.extra.some(id => !nodes.some(n => n.id === id))) issue = '自选节点已变化，请重新保存监控范围。'
  for (const n of targets) {
    const slot = counts.get(n.port) || 0
    n.interval = cycles[options.speed][slot]
    counts.set(n.port, slot + 1)
    if (!n.interval) issue = '同一远程端口最多监控 6 个节点。'
    if (!n.match || nodes.filter(other => other.match === n.match).length !== 1) issue = '存在重名或无名称节点，已停止生成脚本。'
  }
  if (targets.length > maxTargets) issue = '最多监控 ' + maxTargets + ' 个节点。'
  if (!targets.length) issue ||= '请先绑定代理或选择要监控的节点。'
  if (issue) return { nodes, targets, issue }
  const body = JSON.stringify(targets.map(n => [n.match, n.interval])).replace(/\u2028/g, '\\u2028').replace(/\u2029/g, '\\u2029')
  // Function source inherits the checkout's line endings. Emit one consistent script.
  const compareSource = comparable.toString().replace(/\r/g, '')
  const groupsSource = addGroups.toString().replace(/\r/g, '')
  const revision = hash(compareSource + groupsSource +
    JSON.stringify(targets.map(n => [n.id, n.match, n.port, n.interval]))).slice(0, 10)
  const script = ['// PPM entry observation v1 · ' + revision, compareSource, groupsSource,
    'const main = (config) => addGroups(config, ' + body + ', "PPM-' + revision + '-");', ''].join('\n')
  return { nodes, targets, script, revision, digest: scriptHash(script) }
}
