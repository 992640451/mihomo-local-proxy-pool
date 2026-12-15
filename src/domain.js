export const DEFAULT_PORT_SPECS = [
  { port: 17891, nodeIndex: 0 },
  { port: 17892, nodeIndex: 1 },
  { port: 17893, nodeIndex: 2 },
]

import { buildProxyGroup, DEFAULT_STRATEGY_OPTIONS, normalizePortConfig, PORT_STRATEGIES, portNodeIds } from '../shared/portConfig.js'

export { DEFAULT_STRATEGY_OPTIONS, PORT_STRATEGIES, portNodeIds }

export function normalizePort(port = {}) {
  return normalizePortConfig(port)
}

export function createInitialPorts(nodes, listeners = []) {
  if (listeners.length) return listeners.map(item => normalizePort(item))
  return DEFAULT_PORT_SPECS.map((spec, index) => {
    const node = nodes[spec.nodeIndex] || nodes[index]
    return node ? normalizePort({ id: `port-${spec.port}`, port: spec.port, protocol: 'Mixed', nodeId: node.id, enabled: true, lastChecked: index ? `${index} 分钟前` : '刚刚' }) : null
  }).filter(Boolean)
}

export function dedupePortsByPort(ports = []) {
  const seen = new Set()
  return ports.filter(item => {
    const port = Number(item.port), key = Number.isInteger(port) ? `port:${port}` : `id:${item.id}`
    if (seen.has(key)) return false
    seen.add(key)
    return true
  }).map(normalizePort)
}

export function restorePortState(nodes, listeners = [], saved = []) {
  const nodeIds = new Set(nodes.map(node => node.id))
  const custom = dedupePortsByPort(saved.filter(port => port.managedBy !== 'mihomo' && portNodeIds(port).some(id => nodeIds.has(id))))
    .map(port => normalizePort({ ...port, nodeIds: portNodeIds(port).filter(id => nodeIds.has(id)) }))
  if (listeners.length) return dedupePortsByPort([...createInitialPorts(nodes, listeners), ...custom])
  return custom.length ? custom : createInitialPorts(nodes)
}

export function enrichPort(port, nodes = []) {
  return enrichPorts([port], nodes)[0]
}

export function enrichPorts(ports, nodes = []) {
  const byId = new Map(nodes.map(node => [node.id, node]))
  return ports.map(port => enrichWithIndex(port, byId))
}

function enrichWithIndex(port, byId) {
  const normalized = normalizePort(port)
  const selectedNodes = normalized.nodeIds.map(id => byId.get(id)).filter(Boolean)
  const unavailableNodeIds = normalized.isGlobal ? [] : normalized.nodeIds.filter(id => !byId.has(id))
  const nodeWarning = unavailableNodeIds.length
    ? selectedNodes.length ? `部分节点已失效（${unavailableNodeIds.length}/${normalized.nodeIds.length}）` : '关联节点已失效'
    : !normalized.isGlobal && !normalized.nodeIds.length ? '未配置节点' : ''
  return { ...normalized, node: selectedNodes[0], nodes: selectedNodes, unavailableNodeIds, nodeWarning, strategyMeta: PORT_STRATEGIES[normalized.strategy] }
}

export function nextAvailablePort(ports, start = 17900, end = 17999) {
  const used = new Set(ports.map(item => Number(item.port)))
  for (let value = start; value <= end; value += 1) if (!used.has(value)) return value
  return null
}

export function filterPorts(ports, filters, nodes = []) {
  const enriched = enrichPorts(ports, nodes)
  const matches = portMatcher(filters)
  return ports.filter((_, index) => matches(enriched[index]))
}

export function filterEnrichedPorts(ports, filters) {
  return ports.filter(portMatcher(filters))
}

function portMatcher(filters) {
  const query = filters.query.trim().toLowerCase()
  return port => {
    const selectedNodes = port.nodes
    if (port.isGlobal && filters.provider !== '全部订阅') return false
    if (port.isGlobal && filters.country !== '全部国家') return false
    if (filters.provider !== '全部订阅' && !selectedNodes.some(node => node.provider === filters.provider)) return false
    if (filters.country !== '全部国家' && !selectedNodes.some(node => node.country === filters.country)) return false
    if (['在线', '已启用'].includes(filters.status) && !port.enabled) return false
    if (filters.status === '已停用' && port.enabled) return false
    if (filters.status === '节点异常' && !port.nodeWarning) return false
    if (!query) return true
    const haystack = [proxyName(port), port.configuredNodeName, port.port, port.protocol, port.routeName, port.listenerName, port.nodeWarning, port.isGlobal ? '系统配置 动态路由 全局监听' : '', PORT_STRATEGIES[port.strategy]?.label, ...selectedNodes.flatMap(node => [node.provider, node.country, node.name, node.code])]
    return haystack.join(' ').toLowerCase().includes(query)
  }
}

export function validatePortDraft(draft, ports, editingId = null) {
  const normalized = normalizePort(draft), port = Number(normalized.port), nodeIds = normalized.nodeIds
  if (!Number.isInteger(port) || port < 1024 || port > 65535) return '端口必须是 1024–65535 的整数'
  if (!(port >= 17891 && port <= 17893) && !(port >= 17900 && port <= 17999)) return '可用端口范围为 17891–17893 或 17900–17999'
  if (ports.some(item => item.id !== editingId && Number(item.port) === port)) return `端口 ${port} 已被占用`
  if (!nodeIds.length) return '请至少选择一个代理节点'
  if (nodeIds.length > 64) return '一个代理最多选择 64 个节点，请减少选择'
  if (!PORT_STRATEGIES[normalized.strategy]) return '请选择节点使用方式'
  if (nodeIds.length < PORT_STRATEGIES[normalized.strategy].minNodes) return `${PORT_STRATEGIES[normalized.strategy].label}至少需要 ${PORT_STRATEGIES[normalized.strategy].minNodes} 个节点`
  return ''
}

export function reorderPortNode(nodeIds, nodeId, direction) {
  const current = [...nodeIds], index = current.indexOf(nodeId), next = index + direction
  if (index < 0 || next < 0 || next >= current.length) return current
  ;[current[index], current[next]] = [current[next], current[index]]
  return current
}

export function mergeSelectedNodeIds(selectedIds = [], candidateIds = []) {
  const merged = [], seen = new Set()
  for (const id of [...selectedIds, ...candidateIds]) {
    if (!id || seen.has(id)) continue
    seen.add(id)
    merged.push(id)
  }
  return merged
}

export function proxyAddressesForPort(rawPort = {}, host = '127.0.0.1') {
  const protocol = String(rawPort.protocol || 'Mixed').trim().toUpperCase()
  const endpoint = `${host}:${Number(rawPort.port)}`
  if (protocol === 'HTTP') return [{ protocol: 'HTTP', url: `http://${endpoint}` }]
  if (protocol === 'SOCKS5' || protocol === 'SOCKS') return [{ protocol: 'SOCKS5', url: `socks5h://${endpoint}` }]
  return [
    { protocol: 'HTTP', url: `http://${endpoint}` },
    { protocol: 'SOCKS5', url: `socks5h://${endpoint}` },
  ]
}

export function buildMihomoPortConfig(rawPort, nodes = []) {
  const port = normalizePort(rawPort)
  const names = port.nodeIds.map(id => nodes.find(node => node.id === id)?.name).filter(Boolean)
  const group = buildProxyGroup(port, names)
  const listenerTypes = { Mixed: 'mixed', MIXED: 'mixed', HTTP: 'http', SOCKS5: 'socks' }
  return { proxyGroup: group, listener: { name: `ppm-${port.port}`, type: listenerTypes[port.protocol] || String(port.protocol || 'mixed').toLowerCase(), listen: '127.0.0.1', port: Number(port.port), proxy: group.name, udp: true } }
}

export function removePortById(ports, id) { return ports.filter(item => item.id !== id) }

export function proxyName(port) {
  if (port.alias) return port.alias
  if (port.isGlobal) return '全局代理'
  const regions = [...new Set(port.nodes?.map(node => node.country).filter(Boolean))]
  if (regions.length) return regions.length === 1 ? regions[0] + '代理' : '多地区代理'
  return port.node?.name || port.configuredNodeName || (port.port ? `本地代理 ${port.port}` : '本地代理')
}

export function poolLabel(port, { address = false } = {}) {
  const endpoint = address ? `127.0.0.1:${port.port}` : String(port.port)
  const name = proxyName(port)
  const node = port.node?.name || port.configuredNodeName
  const route = port.strategy === 'select' && port.nodeIds?.length === 1 ? '固定节点' : port.routeName
  return [!address && name === `本地代理 ${port.port}` ? '本地代理' : name, endpoint,
    port.nodeWarning, node !== name && node, address && port.protocol, route]
    .filter(Boolean).join(' · ')
}

export function changeSelection(draft, nodeIds, automatic) {
  return normalizePort({ ...draft, nodeIds, strategy: automatic ? (nodeIds.length > 1 ? 'fallback' : 'select') : draft.strategy })
}

export function connectionSummary(result) {
  const exit = result.distribution[0]
  const state = !result.successes ? 'offline' : result.failures ? 'partial' : 'online'
  return {
    state, checkedAt: result.checkedAt, latencyMs: exit?.averageLatencyMs,
    country: exit?.country, detail: state === 'offline' ? '端口已打开，但出口请求失败。请检查节点或稍后重试。'
      : state === 'partial' ? `仅 ${result.successes}/${result.attempts} 次请求成功，请检查节点。` : '',
  }
}

// Keep recent results across refreshes only while the route and session still match.
export function restoreListeners(listeners, previous) {
  const byPort = new Map(previous.map(port => [Number(port.port), port]))
  return dedupePortsByPort(listeners).map(port => {
    const old = byPort.get(Number(port.port))
    if (!old) return port
    const signature = item => JSON.stringify([item.enabled, item.protocol, item.strategy, item.nodeIds,
      item.strategyOptions, item.proxySession?.sessionId, item.isGlobal, item.routeName])
    return signature(old) === signature(port) ? { ...port, listenerCheck: old.listenerCheck, egress: old.egress } : port
  })
}
