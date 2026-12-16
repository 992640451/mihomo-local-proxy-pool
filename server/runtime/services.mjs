import { readFileSync } from 'node:fs'
import path from 'node:path'
import { DiagnosticService } from '../diagnostics/service.mjs'
import { buildNativeCatalog, defaultConfigDir, loadSubscriptionCatalog } from '../subscriptionCatalog.mjs'
import { verifyProxyPool } from '../egressProbe.mjs'
import { SubscriptionService } from '../subscriptions/service.mjs'
import { EntrySync } from '../subscriptions/entrySync.mjs'
import { localEntrySource } from '../subscriptions/entrySource.mjs'
import { RecoveryService } from '../recovery/service.mjs'
import { createMutationGate } from '../recovery/mutationGate.mjs'
import { readBuildInfo } from './buildInfo.mjs'
import { ObservationController } from '../observability/controller.mjs'
import { ObservationService } from '../observability/service.mjs'
import { UpdateService, launchPortableWorker } from '../updates/service.mjs'
import { RoxyIntegrationService } from '../browser/roxyService.mjs'
import { AdbClient } from '../devices/adb.mjs'
import { BridgeClient } from '../devices/bridge.mjs'
import { DeviceStore } from '../devices/store.mjs'
import { DeviceService } from '../devices/service.mjs'
import {
  applyEmbeddedSubscriptionChange, embeddedCoreStatus, embeddedListeners, endEmbeddedProxySession,
  ensureEmbeddedCore, exportEmbeddedCoreState, getEmbeddedProxySession, restoreEmbeddedCoreState,
  startEmbeddedProxySession, syncEmbeddedCore, validateEmbeddedCoreState,
} from '../embeddedCore.mjs'
import { checkListeners, isUpdateMaintenance } from '../updates/runtime.mjs'

export async function createServices(config, stores) {
  const { root, embeddedCore, subscriptionMode, probeHost, files, updateDirectory } = config
  const {
    proxySessionStore, roxyStore, tokenStore, observationStore, auditStore, sessionStore, subscriptionStore,
  } = stores
  const startedAt = Date.now()
  const buildInfo = readBuildInfo(root)
  const appVersion = buildInfo.version || 'unknown'
  const updateKeys = JSON.parse(readFileSync(path.join(root, 'release', 'update-public-keys.json'), 'utf8'))
  const updateService = new UpdateService({ deploymentMode: config.deploymentMode, directory: updateDirectory, version: appVersion, keys: updateKeys, launch: () => launchPortableWorker(updateDirectory) })
  const mutationGate = createMutationGate()

  const subscriptionService = subscriptionStore ? new SubscriptionService({
    store: subscriptionStore,
    mode: subscriptionMode,
    legacySource: config.legacySource || defaultConfigDir(),
    fetchOptions: config.fetchOptions,
  }) : null
  await subscriptionService?.initialize()

  const coreOptions = { proxySessionStore }
  if (subscriptionService) {
    coreOptions.dnsSources = () => subscriptionStore.activeDnsSources()
    coreOptions.definitionProvider = () => subscriptionService.getDefinitions({ includeOrphaned: true, includeDisabled: true })
  }

  async function loadLiveCatalog() {
    const source = defaultConfigDir()
    const catalog = subscriptionService
      ? buildNativeCatalog(subscriptionService.list(), subscriptionService.getDefinitions())
      : await loadSubscriptionCatalog(source)
    if (embeddedCore) catalog.listeners = await embeddedListeners(source, coreOptions)
    return catalog
  }

  const deviceStore = new DeviceStore(files.devices)
  await deviceStore.initialize()
  const bridge = config.adbBridgeToken ? new BridgeClient(config.adbBridgeToken) : null
  const controller = new ObservationController()
  let entrySync = null
  if (embeddedCore && subscriptionService && files.stateFile) {
    entrySync = new EntrySync({
      directory: path.dirname(files.stateFile), store: subscriptionStore,
      source: bridge || (process.platform === 'win32' ? localEntrySource() : null),
      gate: mutationGate, audit: auditStore,
      async activeNodes() {
        const state = await exportEmbeddedCoreState(coreOptions)
        return new Set(Object.values(state.ports).filter(p => p.enabled !== false).flatMap(p => p.nodeIds))
      },
      async checkLive(id) {
        try { await controller.delay(id, { timeoutMs: 6000 }); return true }
        catch (error) {
          // An unreachable controller is not evidence of a failed proxy.
          if (error.message.includes('HTTP 503') || error.message.includes('HTTP 504')) return false
          throw error
        }
      },
      commit: change => applyEmbeddedSubscriptionChange(defaultConfigDir(), async synchronize => {
        proxySessionStore?.assertIdle()
        return change(synchronize)
      }, coreOptions),
    })
    await entrySync.initialize()
    coreOptions.entrySync = entrySync
  }
  const deviceService = new DeviceService({
    adb: bridge ?? new AdbClient(), store: deviceStore, loadCatalog: loadLiveCatalog,
    checkPort: bridge ? port => bridge.checkPort(port) : undefined,
    supported: config.deploymentMode !== 'container' || Boolean(bridge),
  })

  let roxyService = null
  if (roxyStore && embeddedCore) {
    roxyService = new RoxyIntegrationService({
      store: roxyStore,
      host: config.roxyHost,
      loadCatalog: loadLiveCatalog,
      proxySessionStore,
      startSession: (port, input) => startEmbeddedProxySession(defaultConfigDir(), port, input, coreOptions),
      endSession: (port, sessionId) => endEmbeddedProxySession(defaultConfigDir(), port, sessionId, coreOptions),
      getSession: port => getEmbeddedProxySession(defaultConfigDir(), port, coreOptions),
    })
  }

  if (subscriptionService) {
    if (embeddedCore) subscriptionService.applyChange = async change => {
      const result = await applyEmbeddedSubscriptionChange(defaultConfigDir(), change, coreOptions)
      if (entrySync?.timer) entrySync.request(undefined, 'refresh')
      return result
    }
    subscriptionService.runScheduledRefresh = operation => mutationGate.runMutation(operation)
    subscriptionService.onScheduledRefresh = async event => {
      try {
        if (!event.ok) throw event.error
        auditStore.record({ actor: 'scheduler', action: 'subscription.refresh', targetType: 'subscription', targetId: event.subscription.id, message: `已自动刷新订阅“${event.subscription.name}”`, metadata: { nodeCount: event.subscription.nodeCount } })
      } catch (error) {
        auditStore.record({ actor: 'scheduler', action: 'subscription.refresh', outcome: 'failure', targetType: 'subscription', targetId: event.subscription?.id, message: `自动刷新订阅失败：${error.message}` })
      }
    }
  }

  const observationService = new ObservationService({
    store: observationStore, controller, loadCatalog: loadLiveCatalog,
    verifyPool: verifyProxyPool, probeHost, auditStore, mutationGate, enabled: embeddedCore,
    onPortFailure: port => {
      if (!entrySync?.timer) return
      const providers = new Set(subscriptionStore.definitions().filter(n => port.nodeIds?.includes(n.id)).map(n => n.providerId))
      const failed = entrySync.subscriptions().find(s => providers.has(s.id))
      if (failed) entrySync.request(failed.id, 'failure')
    },
  })
  const recoveryService = new RecoveryService({
    subscriptionStore,
    beforeRestore: () => proxySessionStore?.assertIdle(),
    appVersion,
    exportPorts: embeddedCore ? () => exportEmbeddedCoreState(coreOptions) : null,
    restorePorts: embeddedCore ? state => restoreEmbeddedCoreState(defaultConfigDir(), state, coreOptions) : null,
    validatePorts: embeddedCore ? (state, subscriptions) => validateEmbeddedCoreState(state, new Set(subscriptions.flatMap(item => item.nodes.map(node => node.id))), coreOptions) : null,
    suspend: subscriptionService ? () => {
      const status = subscriptionService.schedulerStatus()
      if (status.refreshing) throw new Error('订阅正在刷新，请等待刷新完成后重试恢复')
      if (status.running) subscriptionService.stopScheduler({ paused: true })
      return status.running
    } : null,
    resume: subscriptionService ? wasRunning => { if (wasRunning) subscriptionService.startScheduler() } : null,
  })
  const diagnosticService = new DiagnosticService({
    appVersion,
    startedAt,
    subscriptionStore,
    subscriptionService,
    sessionStore,
    tokenStore,
    auditStore,
    observationStore,
    observationService,
    embeddedCore,
    embeddedCoreStatus,
    loadLiveCatalog,
    dataFiles: [
      files.subscriptions, files.sessions, files.audit, files.observations, files.tokens,
      roxyStore ? files.browser : null, files.stateFile,
    ].filter(value => value && value !== ':memory:'),
    deploymentMode: config.deploymentMode,
  })

  async function prepareCore() {
    if (!embeddedCore) return
    await ensureEmbeddedCore(defaultConfigDir(), { ...coreOptions, portCreationTimes: auditStore.portCreationTimes() })
    // Compose may leave Mihomo running during an app-only update.
    if ((await embeddedCoreStatus()).reachable) await syncEmbeddedCore(defaultConfigDir(), coreOptions)
  }

  async function checkReadiness() {
    stores.checkIntegrity()
    const catalog = await loadLiveCatalog()
    if (!embeddedCore) return
    if (!(await embeddedCoreStatus()).reachable) throw new Error('Mihomo 尚未就绪')
    await checkListeners(catalog.listeners || [], probeHost)
  }

  return {
    appVersion, buildInfo, startedAt, mutationGate, updateService, subscriptionService, deviceService, entrySync,
    roxyService, observationService, recoveryService, diagnosticService, loadLiveCatalog, coreOptions,
    embeddedCoreStatus, prepareCore, checkReadiness, inMaintenance: () => isUpdateMaintenance(updateDirectory),
  }
}
