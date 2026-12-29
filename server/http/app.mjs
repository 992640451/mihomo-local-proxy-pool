import express from 'express'
import path from 'node:path'
import { applyMihomoPort, deleteMihomoPort } from '../mihomoConfig.mjs'
import { probeProxyEgress, verifyProxyPool } from '../egressProbe.mjs'
import { requestContext } from './requestContext.mjs'
import { apiNotFound, apiUnhandledError } from './responses.mjs'
import { registerAuthRoutes } from '../routes/auth.mjs'
import { registerAuditRoutes } from '../routes/audit.mjs'
import { registerPortRoutes } from '../routes/ports.mjs'
import { registerReliabilityRoutes } from '../routes/reliability.mjs'
import { registerSubscriptionRoutes } from '../routes/subscriptions.mjs'
import { registerZiyoumaoRoutes } from '../routes/ziyoumao.mjs'
import { registerHealthRoute, registerRuntimeRoute } from '../routes/system.mjs'
import { RECOVERY_MAX_REQUEST_BYTES } from '../../shared/recoveryLimits.js'
import { createOriginGuard, securityHeaders } from '../security/http.mjs'
import { registerObservationRoutes } from '../routes/observability.mjs'
import { versionedRegistrar } from '../automation/versioned.mjs'
import { registerTokenRoutes } from '../routes/tokens.mjs'
import { registerAutomationRoutes } from '../routes/automation.mjs'
import { registerUpdateRoutes } from '../routes/updates.mjs'
import { registerBrowserRoutes } from '../routes/browser.mjs'
import { registerDeviceRoutes } from '../routes/devices.mjs'
import { defaultConfigDir } from '../subscriptionCatalog.mjs'
import { applyEmbeddedPort, deleteEmbeddedPort, embeddedPortStatus } from '../embeddedCore.mjs'
import { updateControlAuthorized } from '../updates/runtime.mjs'

// Registration order is part of the API contract. This factory never listens or opens stores.
export function createApp(config, stores, services) {
  const { root, auth, origin, updateDirectory, subscriptionMode, embeddedCore, probeHost } = config
  const { auditStore, tokenStore, sessionStore, observationStore } = stores
  const {
    appVersion, buildInfo, startedAt, mutationGate, updateService, subscriptionService, deviceService,
    roxyService, observationService, recoveryService, diagnosticService, loadLiveCatalog, coreOptions,
    embeddedCoreStatus, checkReadiness, inMaintenance,
  } = services
  const app = express()
  app.disable('x-powered-by')
  app.use(requestContext)
  app.use(securityHeaders)
  app.use('/api', createOriginGuard(origin))
  app.use('/api/recovery', express.json({ limit: RECOVERY_MAX_REQUEST_BYTES }))
  app.use(['/api/config', '/api/v1/config'], express.json({ limit: RECOVERY_MAX_REQUEST_BYTES }))
  app.use(express.json({ limit: '6mb' }))
  registerHealthRoute(app)
  app.get('/internal/update-ready', async (req, res) => {
    res.set('Cache-Control', 'no-store')
    if (!updateControlAuthorized(req, updateDirectory)) return res.status(403).json({ error: 'forbidden' })
    try {
      await checkReadiness()
      res.json({ ready: true, version: appVersion, revision: buildInfo.revision })
    } catch { res.status(503).json({ ready: false, version: appVersion, revision: buildInfo.revision }) }
  })
  app.use('/api', (req, res, next) => {
    if (inMaintenance() && !['GET', 'HEAD'].includes(req.method) && !req.path.startsWith('/system/updates')) return res.status(503).json({ error: 'UPDATE_IN_PROGRESS', detail: '版本更新正在进行，请等待服务恢复' })
    next()
  })

  const { requireAuth } = registerAuthRoutes(app, { ...auth, sessionStore, tokenStore, auditStore })
  app.use('/api', requireAuth)
  registerUpdateRoutes(app, { service: updateService, auditStore })
  registerTokenRoutes(app, { tokenStore, configured: auth.configured, auditStore })
  registerBrowserRoutes(app, { service: roxyService, auditStore, mutationGate })
  registerDeviceRoutes(app, { service: deviceService, auditStore, mutationGate })
  registerZiyoumaoRoutes(app, { subscriptionService, auditStore, mutationGate, entrySync: services.entrySync })

  // Only explicitly allowlisted operations are exposed under /api/v1.
  const api = versionedRegistrar(app, { auditStore })
  registerAutomationRoutes(api, { recoveryService, loadLiveCatalog, auditStore, mutationGate })
  registerObservationRoutes(api, { service: observationService, store: observationStore, auditStore, mutationGate })
  registerSubscriptionRoutes(api, { subscriptionService, subscriptionMode, embeddedCore, loadLiveCatalog, auditStore, mutationGate })
  registerRuntimeRoute(api, { startedAt, appVersion, buildInfo, embeddedCore, embeddedCoreStatus, loadLiveCatalog })
  registerAuditRoutes(api, { auditStore, mutationGate })
  registerReliabilityRoutes(api, { recoveryService, diagnosticService, auditStore, mutationGate })
  registerPortRoutes(api, {
    probeHost,
    embeddedCore,
    coreOptions,
    defaultConfigDir,
    loadLiveCatalog,
    applyEmbeddedPort,
    applyMihomoPort,
    deleteEmbeddedPort,
    deleteMihomoPort,
    embeddedPortStatus,
    probeProxyEgress,
    verifyProxyPool,
    observationService,
    auditStore,
    mutationGate,
    browserService: roxyService,
  })
  app.use('/api', apiNotFound)
  app.use(express.static(path.join(root, 'dist'), { setHeaders: (res, file) => { if (file.endsWith('.html')) res.setHeader('Cache-Control', 'no-store') } }))
  app.use((_req, res) => res.set('Cache-Control', 'no-store').sendFile(path.join(root, 'dist', 'index.html')))
  app.use(apiUnhandledError)
  return app
}
