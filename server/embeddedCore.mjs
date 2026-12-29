import { createHash, randomBytes } from 'node:crypto'
import { mkdir, readFile, rename, stat, unlink, writeFile } from 'node:fs/promises'
import path from 'node:path'
import YAML from 'yaml'
import { subscriptionDns } from './subscriptions/dns.mjs'
import { applyZiyoumaoHosts } from './subscriptions/ziyoumao.mjs'
import { createNodeRepairPlanner } from './subscriptions/nodeRepair.mjs'
import { buildProxyGroup, LISTENER_TYPES, normalizePortConfig, PORT_STRATEGIES, validatePortConfig } from '../shared/portConfig.js'
import { SESSION_STRATEGY, nodeFingerprint, publicSession, sessionError } from './proxySessionStore.mjs'
import { beginProxySession, finishProxySession, requireSessionPort, sessionSnapshot } from './proxySessions.mjs'

let mutationQueue = Promise.resolve()

function emptyState() { return { version: 2, ports: {} } }

function normalizeState(value = {}) {
  const state = emptyState()
  for (const [port, item] of Object.entries(value?.ports && typeof value.ports === 'object' ? value.ports : {})) {
    state.ports[String(port)] = normalizePortConfig({ ...item, port: Number(port) })
  }
  return state
}

function serializeMutation(operation) {
  const result = mutationQueue.then(operation, operation)
  mutationQueue = result.catch(() => {})
  return result
}

async function exists(filename) {
  try { await stat(filename); return true } catch { return false }
}

async function atomicWrite(filename, content) {
  await mkdir(path.dirname(filename), { recursive: true })
  const temporary = `${filename}.ppm-${process.pid}-${randomBytes(4).toString('hex')}.tmp`
  await writeFile(temporary, content, 'utf8')
  await rename(temporary, filename)
}

function nodeId(providerId, name, fileSource = false) {
  return createHash('sha1').update(fileSource ? `mihomo:${name}` : `${providerId}:${name}`).digest('hex').slice(0, 16)
}

async function loadDefinitions(source) {
  const info = await stat(source)
  if (info.isFile()) {
    const doc = YAML.parse(await readFile(source, 'utf8')) || {}
    return (doc.proxies || []).filter(item => item?.name).map(raw => ({
      id: nodeId('mihomo-local', raw.name, true), providerId: 'mihomo-local', provider: 'Mihomo 本地配置', raw,
    }))
  }
  const profiles = YAML.parse(await readFile(path.join(source, 'profiles.yaml'), 'utf8')) || {}
  const definitions = []
  for (const profile of (profiles.items || []).filter(item => item.type === 'remote' && item.file)) {
    const filename = path.join(source, 'profiles', profile.file)
    if (!await exists(filename)) continue
    const doc = YAML.parse(await readFile(filename, 'utf8')) || {}
    for (const raw of doc.proxies || []) {
      if (!raw?.name) continue
      definitions.push({ id: nodeId(profile.uid, raw.name), providerId: profile.uid, provider: profile.name, raw })
    }
  }
  return definitions
}

function defaultOptions(options = {}) {
  return {
    statePath: options.statePath || process.env.EMBEDDED_CORE_STATE_PATH || '/data/embedded-core.json',
    configPath: options.configPath || process.env.EMBEDDED_CORE_CONFIG_PATH || '/mihomo/config.yaml',
    controllerUrl: options.controllerUrl === undefined ? (process.env.EMBEDDED_CORE_CONTROLLER_URL || '') : options.controllerUrl,
    controllerSecret: options.controllerSecret === undefined ? (process.env.EMBEDDED_CORE_SECRET || '') : options.controllerSecret,
    controllerConfigPath: options.controllerConfigPath || process.env.EMBEDDED_CORE_HOST_CONFIG_PATH || '/home/mihomo/config.yaml',
    portRanges: options.portRanges === undefined ? (process.env.EMBEDDED_CORE_PORT_RANGES || '') : options.portRanges,
    listenerHost: options.listenerHost || process.env.EMBEDDED_CORE_LISTENER_HOST || '0.0.0.0',
    controllerAddress: options.controllerAddress || process.env.EMBEDDED_CORE_CONTROLLER_ADDRESS || '0.0.0.0:9090',
    dnsSources: options.dnsSources,
    entrySync: options.entrySync,
    definitionProvider: typeof options.definitionProvider === 'function' ? options.definitionProvider : null,
    proxySessionStore: options.proxySessionStore || null,
    deviceService: options.deviceService,
    browserService: options.browserService,
  }
}

async function resolveDefinitions(source, options) {
  return options.definitionProvider ? await options.definitionProvider() : loadDefinitions(source)
}

function portAllowed(port, ranges) {
  if (!ranges) return true
  return String(ranges).split(',').some(part => {
    const [start, end = start] = part.trim().split('-').map(Number)
    return Number.isInteger(start) && Number.isInteger(end) && port >= start && port <= end
  })
}

async function readState(options) {
  try {
    const parsed = JSON.parse(await readFile(options.statePath, 'utf8'))
    return normalizeState(parsed)
  } catch (error) {
    if (error?.code !== 'ENOENT') throw error
    return null
  }
}

async function backupLegacyState(options) {
  try {
    const raw = await readFile(options.statePath, 'utf8')
    const parsed = JSON.parse(raw)
    if (Number(parsed?.version || 1) >= 2) return null
    const backupPath = `${options.statePath}.v1.bak`
    if (!await exists(backupPath)) await atomicWrite(backupPath, raw)
    return backupPath
  } catch (error) {
    if (error?.code === 'ENOENT') return null
    throw error
  }
}

async function migrateState(source, definitions) {
  const state = emptyState()
  const sourceInfo = await stat(source)
  const runtimePath = sourceInfo.isFile() ? source : path.join(source, 'clash-verge.yaml')
  if (!await exists(runtimePath)) return state
  const runtime = YAML.parse(await readFile(runtimePath, 'utf8')) || {}
  for (const listener of runtime.listeners || []) {
    const port = Number(listener?.port)
    if (!Number.isInteger(port) || port < 1024 || port > 65535 || !listener?.proxy) continue
    const candidates = definitions.filter(item => item.raw.name === listener.proxy)
    if (!candidates.length) continue
    const chosen = candidates[0]
    state.ports[String(port)] = {
      nodeId: chosen.id,
      nodeIds: [chosen.id],
      strategy: 'select',
      protocol: ({ mixed: 'Mixed', http: 'HTTP', socks: 'SOCKS5' })[String(listener.type || '').toLowerCase()] || 'Mixed',
      enabled: true,
    }
  }
  return state
}

async function buildConfig(state, definitions, options) {
  const byId = new Map(definitions.map(item => [item.id, item]))
  const proxies = new Map(), proxyGroups = [], listeners = []
  // Make enabled subscription nodes measurable before they are assigned to a port.
  // Merely loading a proxy does not create a listener or trigger a health check.
  for (const definition of definitions) {
    if (definition.active === false || definition.subscriptionEnabled === false) continue
    const name = `ppm-node-${definition.id}`
    proxies.set(name, { ...definition.raw, name })
  }
  for (const [portText, rawItem] of Object.entries(state.ports).sort(([a], [b]) => Number(a) - Number(b))) {
    const item = normalizePortConfig({ ...rawItem, port: Number(portText) })
    if (!item.enabled) continue
    const internalNames = item.nodeIds.map(id => {
      const definition = byId.get(id)
      if (!definition) throw new Error(`端口 ${portText} 的订阅节点已不存在：${id}`)
      const internalName = `ppm-node-${definition.id}`
      if (!proxies.has(internalName)) proxies.set(internalName, { ...definition.raw, name: internalName })
      return internalName
    })
    const proxyGroup = buildProxyGroup(item, internalNames)
    if (item.strategy === SESSION_STRATEGY) {
      const session = options.proxySessionStore?.current(Number(portText))
      if (session && ['active', 'activating'].includes(session.state)) {
        const definition = byId.get(session.nodeId)
        if (!definition || definition.active === false || definition.subscriptionEnabled === false || !item.nodeIds.includes(session.nodeId) || nodeFingerprint(definition.raw) !== session.nodeFingerprint) {
          throw sessionError(`端口 ${portText} 的会话节点被修改或停用，请先结束使用`)
        }
        proxyGroup.proxies = [`ppm-node-${session.nodeId}`]
      }
    }
    proxyGroups.push(proxyGroup)
    listeners.push({
      name: `ppm-${portText}`,
      type: LISTENER_TYPES[item.protocol] || 'mixed',
      listen: options.listenerHost,
      port: Number(portText),
      proxy: proxyGroup.name,
      udp: true,
    })
  }
  if (options.entrySync) options.entrySync.apply(definitions, proxies)
  else await applyZiyoumaoHosts(options.statePath, proxies)
  const dns = options.dnsSources && await subscriptionDns(options.dnsSources(), definitions, proxies)
  return {
    ...(dns ? { dns } : {}),
    'allow-lan': options.listenerHost !== '127.0.0.1' && options.listenerHost !== '::1',
    'bind-address': options.listenerHost === '0.0.0.0' ? '*' : options.listenerHost,
    mode: 'rule',
    'log-level': 'info',
    ipv6: true,
    'external-controller': options.controllerAddress,
    secret: options.controllerSecret,
    proxies: [...proxies.values()],
    'proxy-groups': proxyGroups,
    listeners,
    rules: ['MATCH,DIRECT'],
  }
}

async function reloadCore(options, force = true) {
  if (!options.controllerUrl) return { reloaded: false, reloadRequired: true }
  const response = await fetch(`${options.controllerUrl.replace(/\/$/, '')}/configs?force=${force}`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json', ...(options.controllerSecret ? { Authorization: `Bearer ${options.controllerSecret}` } : {}) },
    body: JSON.stringify({ path: options.controllerConfigPath }),
    signal: AbortSignal.timeout(10000),
  })
  if (!response.ok) throw new Error(`Mihomo 核心重载失败：HTTP ${response.status} ${await response.text()}`)
  return { reloaded: true, reloadRequired: false }
}

async function persist(source, state, options, shouldReload) {
  const definitions = await resolveDefinitions(source, options)
  const config = await buildConfig(state, definitions, options)
  const json = JSON.stringify(state, null, 2) + '\n'
  const yaml = YAML.stringify(config)
  const unchangedConfig = !shouldReload && await readFile(options.configPath, 'utf8').catch(() => null) === yaml
  if (shouldReload || await readFile(options.statePath, 'utf8').catch(() => null) !== json) await atomicWrite(options.statePath, json)
  if (!unchangedConfig) await atomicWrite(options.configPath, yaml)
  const reload = shouldReload ? await reloadCore(options) : { reloaded: false, reloadRequired: Boolean(options.controllerUrl) }
  return { definitions, config, unchangedConfig, ...reload }
}

export function isEmbeddedCoreEnabled(env = process.env) {
  return String(env.EMBEDDED_CORE_ENABLED || '').trim().toLowerCase() === 'true'
}

export async function ensureEmbeddedCore(source, rawOptions = {}) {
  const options = defaultOptions(rawOptions)
  options.proxySessionStore?.recoverInterrupted()
  const definitions = await resolveDefinitions(source, options)
  const legacyBackupPath = await backupLegacyState(options)
  const existing = await readState(options)
  const state = existing || (options.definitionProvider ? emptyState() : await migrateState(source, definitions))
  for (const [port, item] of Object.entries(state.ports)) {
    const firstApply = rawOptions.portCreationTimes?.get(port)
    if (!item.createdAt && firstApply) item.createdAt = firstApply
  }
  const result = await persist(source, state, options, false)
  return { migrated: !existing || Boolean(legacyBackupPath), legacyBackupPath, ports: Object.keys(state.ports).length, configPath: options.configPath, ...result }
}

export function syncEmbeddedCore(source, rawOptions = {}) {
  return serializeMutation(async () => {
    const options = defaultOptions(rawOptions), state = await readState(options) || emptyState()
    return persist(source, state, options, true)
  })
}

// Already inside the core mutation queue. End only the session owned by the
// bound browser, without queueing another mutation behind this one.
async function endBoundSessions(source, ports, options) {
  const sessions = []
  for (const port of ports) {
    const session = options.proxySessionStore?.current(port)
    if (!session) continue
    if (!options.browserService?.ownsSession(port, session)) {
      throw sessionError(`请先结束端口 ${port} 的独立代理会话。`)
    }
    sessions.push(session)
  }
  for (const session of sessions) {
    await finishProxySession(await sessionContext(source, session.port, options), session.sessionId)
  }
}

async function releaseBindings(ports, options) {
  if (!ports.size) return
  await options.deviceService?.disconnectPorts(ports)
  if (options.browserService) {
    for (const port of ports) await options.browserService.deleteBinding(port)
  }
}

function removeSubscriptionNodes(state, removedNodeIds) {
  const affected = new Set()
  for (const [key, pool] of Object.entries(state.ports)) {
    const nodeIds = pool.nodeIds.filter(id => !removedNodeIds.has(id))
    if (nodeIds.length === pool.nodeIds.length) continue
    affected.add(Number(key))
    if (!nodeIds.length) {
      delete state.ports[key]
      continue
    }
    pool.nodeIds = nodeIds
    pool.nodeId = nodeIds[0]
    if (nodeIds.length === 1) {
      // Never turn a session-gated listener into an always-open proxy.
      if (pool.strategy === SESSION_STRATEGY) pool.enabled = false
      pool.strategy = 'select'
    }
  }
  return affected
}

// Subscription activation and port writes share one queue: a rejected candidate
// must not escape into another port write, nor roll back a concurrent change.
export function applyEmbeddedSubscriptionChange(source, change, rawOptions = {}) {
  return serializeMutation(async () => {
    const options = defaultOptions(rawOptions)
    let previous, removalState, affected
    const prepareRemoval = async nodeIds => {
      removalState = await readState(options) || emptyState()
      affected = removeSubscriptionNodes(removalState, nodeIds)
      await endBoundSessions(source, affected, options)
    }
    let touched = false, entryOnly = false
    try {
      return await change(async (update = {}) => {
        if (!options.controllerUrl) throw new Error('Mihomo Controller 未配置，不能确认订阅配置有效')
        // Rollback must not reopen a browser session that was already drained.
        previous = await Promise.all([options.statePath, options.configPath].map(async filename => {
          try { return await readFile(filename, 'utf8') } catch (error) { if (error.code === 'ENOENT') return null; throw error }
        }))
        // Entry rotation must not regenerate DNS, proxy groups or listeners.
        // Keep the original state file and update only the chosen destinations.
        if (update.nodeIds) {
          const config = YAML.parse(previous[1])
          const targets = new Set(update.nodeIds.map(id => 'ppm-node-' + id))
          for (const proxy of config.proxies) {
            if (targets.delete(proxy.name)) proxy.server = update.address
          }
          if (targets.size) throw new Error('目标节点已变更，请稍后重试。')
          entryOnly = true
          await atomicWrite(options.configPath, YAML.stringify(config))
          touched = true
          await reloadCore(options, false)
          return
        }
        const state = removalState || await readState(options) || emptyState()
        touched = true
        await persist(source, state, options, true)
        if (affected) await releaseBindings(affected, options)
      }, prepareRemoval)
    } catch (error) {
      if (touched) {
        const failures = []
        for (const [index, filename] of [options.statePath, options.configPath].entries()) {
          if (entryOnly && index === 0) continue
          try {
            if (previous[index] === null) await unlink(filename).catch(cause => { if (cause.code !== 'ENOENT') throw cause })
            else await atomicWrite(filename, previous[index])
          } catch { failures.push(index === 0 ? '端口状态文件' : '核心配置文件') }
        }
        // Restore the running core too: a timeout/commit failure may occur after
        // the core accepted the candidate. Do not report such a rollback as OK.
        if (previous[1] !== null && !failures.length) {
          try { await reloadCore(options, !entryOnly) } catch { failures.push('核心运行状态') }
        }
        if (failures.length) throw new Error(`订阅变更失败；${failures.join('、')}回滚失败，请检查核心和磁盘`, { cause: error })
      }
      throw error
    }
  })
}

export async function exportEmbeddedCoreState(rawOptions = {}) {
  const options = defaultOptions(rawOptions)
  return structuredClone(await readState(options) || emptyState())
}

// Pure validation shared by dry-run and actual restoration. No files or core calls.
export function validateEmbeddedCoreState(rawState, availableNodeIds, rawOptions = {}) {
  const options = defaultOptions(rawOptions)
  if (!rawState || typeof rawState !== 'object' || Array.isArray(rawState) || !rawState.ports || typeof rawState.ports !== 'object' || Array.isArray(rawState.ports)) throw new Error('恢复数据中的端口配置无效')
  if (![1, 2].includes(Number(rawState.version || 1))) throw new Error(`端口配置版本 v${rawState.version} 不受支持`)
  const nextState = emptyState()
  for (const [portText, rawItem] of Object.entries(rawState.ports)) {
    const port = Number(portText)
    if (!Number.isInteger(port) || String(port) !== portText || !rawItem || typeof rawItem !== 'object' || Array.isArray(rawItem)) throw new Error(`恢复数据包含无效端口：${portText}`)
    nextState.ports[portText] = validatePortConfig({ ...rawItem, port }, { availableNodeIds, portAllowed: value => portAllowed(value, options.portRanges) })
  }
  return nextState
}

export function restoreEmbeddedCoreState(source, rawState, rawOptions = {}) {
  return serializeMutation(async () => {
    const options = defaultOptions(rawOptions)
    options.proxySessionStore?.assertIdle()
    const definitions = await resolveDefinitions(source, options)
    const availableNodeIds = new Set(definitions.map(item => item.id))
    const nextState = validateEmbeddedCoreState(rawState, availableNodeIds, options)
    const previousState = await readState(options)
    const previousConfig = await exists(options.configPath) ? await readFile(options.configPath, 'utf8') : null
    try {
      const result = await persist(source, nextState, options, true)
      return { ports: Object.keys(nextState.ports).length, reloaded: result.reloaded, reloadRequired: result.reloadRequired }
    } catch (error) {
      if (previousState) await atomicWrite(options.statePath, `${JSON.stringify(previousState, null, 2)}\n`).catch(() => {})
      else await unlink(options.statePath).catch(() => {})
      if (previousConfig !== null) await atomicWrite(options.configPath, previousConfig).catch(() => {})
      else await unlink(options.configPath).catch(() => {})
      if (previousConfig !== null) await reloadCore(options).catch(() => {})
      throw error
    }
  })
}

export async function embeddedListeners(source, rawOptions = {}) {
  const options = defaultOptions(rawOptions), state = await readState(options) || emptyState()
  const definitions = await resolveDefinitions(source, options), byId = new Map(definitions.map(item => [item.id, item]))
  const planRepair = createNodeRepairPlanner(byId)
  return Object.entries(state.ports).map(([port, rawItem]) => {
    const item = normalizePortConfig({ ...rawItem, port: Number(port) })
    const selected = item.nodeIds.map(id => byId.get(id)).filter(Boolean)
    const missing = item.nodeIds.find(id => !byId.has(id))
    return {
      id: `embedded-listener-${port}`,
      port: Number(port),
      ...(item.createdAt ? { createdAt: item.createdAt } : {}),
      protocol: ({ mixed: 'Mixed', http: 'HTTP', socks: 'SOCKS5' })[String(LISTENER_TYPES[item.protocol] || '').toLowerCase()] || 'Mixed',
      listen: options.listenerHost,
      routeName: `${PORT_STRATEGIES[item.strategy].label} · ${item.nodeIds.length} 节点`,
      listenerName: `ppm-${port}`,
      // Keep the configured name available even after a refresh retires this ID.
      configuredNodeName: byId.get(item.nodeId)?.raw?.name,
      nodeRepair: planRepair(item),
      nodeId: item.nodeId,
      nodeIds: item.nodeIds,
      strategy: item.strategy,
      strategyOptions: item.strategyOptions,
      ...(item.strategy === SESSION_STRATEGY ? { proxySession: publicSession(options.proxySessionStore?.current(Number(port))) } : {}),
      enabled: item.enabled !== false,
      managedBy: 'embedded-mihomo',
      lastChecked: item.enabled === false ? '配置已停用' : missing ? `节点已不存在：${missing}` : `受管监听 · 首选 ${selected[0]?.raw?.name || '未知'}`,
    }
  })
}

async function writeEmbeddedPort(source, options, previousState, definitions, draft) {
  const numericPort = Number(draft.port)
  const availableNodeIds = new Set(definitions.map(item => item.id))
  const normalized = validatePortConfig(draft, {
    availableNodeIds,
    portAllowed: value => portAllowed(value, options.portRanges),
  })
  const primary = definitions.find(item => item.id === normalized.nodeId)
  const previous = previousState.ports[String(numericPort)]
  if (!previous) normalized.createdAt = Date.now()
  else if (previous.createdAt) normalized.createdAt = previous.createdAt
  options.proxySessionStore?.assertIdle(numericPort)
  if (normalized.strategy === SESSION_STRATEGY && (!options.proxySessionStore || !options.controllerUrl)) throw sessionError('会话轮换需要受管核心、Controller 和持久化会话存储', 'PROXY_SESSION_UNSUPPORTED', 501)
  const previousConfig = await exists(options.configPath) ? await readFile(options.configPath, 'utf8') : null
  const nextState = structuredClone(previousState)
  nextState.version = 2
  nextState.ports[String(numericPort)] = normalized
  try {
    const result = await persist(source, nextState, options, true)
    const listener = result.config.listeners.find(item => item.port === numericPort)
    const proxyGroup = (result.config['proxy-groups'] || []).find(item => item.name === listener?.proxy)
    return { ...normalized, proxy: primary.raw.name, routeName: `${PORT_STRATEGIES[normalized.strategy].label} · ${normalized.nodeIds.length} 节点`, listener, proxyGroup, embeddedCore: true, reloaded: result.reloaded, reloadRequired: result.reloadRequired }
  } catch (error) {
    await atomicWrite(options.statePath, `${JSON.stringify(previousState, null, 2)}\n`).catch(() => {})
    if (previousConfig !== null) await atomicWrite(options.configPath, previousConfig).catch(() => {})
    if (previousConfig !== null) await reloadCore(options).catch(() => {})
    throw error
  }
}

export function applyEmbeddedPort({ source, port, nodeId, nodeIds, strategy, strategyOptions, protocol = 'Mixed', enabled = true, ...rawOptions }) {
  return serializeMutation(async () => {
    const options = defaultOptions(rawOptions)
    const definitions = await resolveDefinitions(source, options)
    const state = await readState(options) || emptyState()
    return writeEmbeddedPort(source, options, state, definitions, {
      port: Number(port), nodeId, nodeIds, strategy, strategyOptions, protocol: String(protocol), enabled,
    })
  })
}

export function repairEmbeddedPort(source, port, revision, rawOptions = {}) {
  return serializeMutation(async () => {
    const options = defaultOptions(rawOptions)
    const state = await readState(options)
    const current = state?.ports[String(Number(port))]
    if (!current) throw Object.assign(new Error('代理不存在，请刷新页面。'), { status: 404, code: 'PORT_NOT_FOUND' })
    // Recompute inside the same queue as refresh and port edits. The client
    // confirms a preview and never supplies the replacement node IDs.
    const definitions = await resolveDefinitions(source, options)
    const byId = new Map(definitions.map(node => [node.id, node]))
    const planRepair = createNodeRepairPlanner(byId)
    const plan = planRepair(current)
    if (!plan?.count || plan.revision !== revision) {
      throw Object.assign(new Error('端口或同名节点已变化，请刷新后重新确认。'), { status: 409, code: 'NODE_REPAIR_STALE' })
    }
    const replacements = new Map(plan.entries.map(entry => [entry.id, entry.replacementId]))
    const nodeIds = current.nodeIds.map(id => replacements.get(id) || id)
    const result = await writeEmbeddedPort(source, options, state, definitions, { ...current, nodeIds })
    return { port: result.port, repaired: plan.count, remaining: plan.entries.length - plan.count,
      reloaded: result.reloaded, reloadRequired: result.reloadRequired }
  })
}

async function deleteEmbeddedPortMutation({ source, port, ...rawOptions }) {
  const numericPort = Number(port)
  if (!Number.isInteger(numericPort) || numericPort < 1024 || numericPort > 65535) throw new Error('端口必须是 1024–65535 的整数')
  const options = defaultOptions(rawOptions), previousState = await readState(options) || emptyState()
  if (!Object.prototype.hasOwnProperty.call(previousState.ports, String(numericPort))) return { port: numericPort, removed: false, embeddedCore: true, reloaded: false, reloadRequired: false }
  const affected = new Set([numericPort])
  await endBoundSessions(source, affected, options)
  const previousConfig = await exists(options.configPath) ? await readFile(options.configPath, 'utf8') : null
  const nextState = structuredClone(previousState); delete nextState.ports[String(numericPort)]
  try {
    const result = await persist(source, nextState, options, true)
    await releaseBindings(affected, options)
    return { port: numericPort, removed: true, listenerRemoved: true, overrideRemoved: false, embeddedCore: true, reloaded: result.reloaded, reloadRequired: result.reloadRequired }
  } catch (error) {
    await atomicWrite(options.statePath, `${JSON.stringify(previousState, null, 2)}\n`).catch(() => {})
    if (previousConfig !== null) await atomicWrite(options.configPath, previousConfig).catch(() => {})
    if (previousConfig !== null) await reloadCore(options).catch(() => {})
    throw error
  }
}

export function deleteEmbeddedPort(options) {
  return serializeMutation(() => deleteEmbeddedPortMutation(options))
}

export async function embeddedCoreStatus(rawOptions = {}) {
  const options = defaultOptions(rawOptions)
  if (!options.controllerUrl) return { enabled: true, reachable: false, version: null }
  try {
    const response = await fetch(`${options.controllerUrl.replace(/\/$/, '')}/version`, { headers: options.controllerSecret ? { Authorization: `Bearer ${options.controllerSecret}` } : {}, signal: AbortSignal.timeout(3000) })
    if (!response.ok) throw new Error(`HTTP ${response.status}`)
    const body = await response.json()
    return { enabled: true, reachable: true, version: body.version || null, meta: body.meta === true }
  } catch (error) { return { enabled: true, reachable: false, version: null, error: error.message } }
}

async function controllerJson(options, pathname) {
  const response = await fetch(`${options.controllerUrl.replace(/\/$/, '')}${pathname}`, {
    headers: options.controllerSecret ? { Authorization: `Bearer ${options.controllerSecret}` } : {},
    signal: AbortSignal.timeout(5000),
  })
  if (!response.ok) throw new Error(`Mihomo Controller 返回 HTTP ${response.status}`)
  return response.json()
}

async function sessionContext(source, port, rawOptions) {
  const options = defaultOptions(rawOptions), numericPort = Number(port)
  if (!Number.isInteger(numericPort) || numericPort < 1024 || numericPort > 65535) throw sessionError('端口无效', 'INVALID_PORT', 400)
  const state = await readState(options) || emptyState(), item = state.ports[String(numericPort)]
  requireSessionPort(item, options.proxySessionStore)
  if (!options.controllerUrl) throw sessionError('Mihomo Controller 未配置', 'PROXY_SESSION_UNSUPPORTED', 501)
  return { port: numericPort, item, store: options.proxySessionStore, definitions: await resolveDefinitions(source, options),
    apply: () => persist(source, state, options, true),
    request: async (pathname, { method = 'GET', timeoutMs = 5000 } = {}) => {
      const response = await fetch(`${options.controllerUrl.replace(/\/$/, '')}${pathname}`, { method, redirect: 'error',
        headers: options.controllerSecret ? { Authorization: `Bearer ${options.controllerSecret}` } : {}, signal: AbortSignal.timeout(timeoutMs) })
      if (!response.ok) { await response.body?.cancel(); throw new Error(`Mihomo Controller HTTP ${response.status}`) }
      if (response.status === 204) return null
      return response.json()
    },
  }
}

export function startEmbeddedProxySession(source, port, input, options = {}) {
  return serializeMutation(async () => beginProxySession(await sessionContext(source, port, options), input))
}
export function endEmbeddedProxySession(source, port, sessionId, options = {}) {
  return serializeMutation(async () => finishProxySession(await sessionContext(source, port, options), sessionId))
}
export function getEmbeddedProxySession(source, port, options = {}) {
  return serializeMutation(async () => {
    const context = await sessionContext(source, port, options)
    return sessionSnapshot(context.port, context.store)
  })
}

export function verifyEmbeddedProxySession(source, port, options, verify) {
  return serializeMutation(async () => {
    const context = await sessionContext(source, port, options)
    if (context.store.current(port)?.state !== 'active') throw sessionError('请先开始使用端口，再验证本次会话', 'PROXY_SESSION_NOT_ACTIVE')
    return verify()
  })
}

export async function embeddedPortStatus(source, port, rawOptions = {}) {
  const numericPort = Number(port), options = defaultOptions(rawOptions)
  if (!Number.isInteger(numericPort)) throw new Error('端口无效')
  const state = await readState(options) || emptyState()
  const item = state.ports[String(numericPort)]
  if (!item) throw new Error('端口配置不存在')
  const definitions = await resolveDefinitions(source, options), byId = new Map(definitions.map(value => [value.id, value]))
  const normalized = normalizePortConfig({ ...item, port: numericPort })
  if (!options.controllerUrl) return { port: numericPort, strategy: normalized.strategy, activeNodeId: null, activeNodeName: null, reachable: false, nodes: [] }
  const groupName = `PPM-${numericPort}`
  const group = await controllerJson(options, `/proxies/${encodeURIComponent(groupName)}`)
  const statuses = await Promise.all(normalized.nodeIds.map(async id => {
    const definition = byId.get(id), internalName = `ppm-node-${id}`
    let detail = null
    try { detail = await controllerJson(options, `/proxies/${encodeURIComponent(internalName)}`) } catch {}
    return { nodeId: id, nodeName: definition?.raw?.name || `缺失节点 ${id}`, healthy: detail ? detail.alive !== false : null, history: Array.isArray(detail?.history) ? detail.history.slice(-1) : [] }
  }))
  const activeInternalName = String(group.now || '')
  const activeNodeId = activeInternalName.startsWith('ppm-node-') ? activeInternalName.slice('ppm-node-'.length) : null
  return {
    port: numericPort,
    strategy: normalized.strategy,
    activeNodeId,
    activeNodeName: activeNodeId ? byId.get(activeNodeId)?.raw?.name || null : null,
    reachable: true,
    nodes: statuses,
  }
}
