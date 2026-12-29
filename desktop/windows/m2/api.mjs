import { createServer } from 'node:http'
import { once } from 'node:events'
import { createApp } from './server/http/app.mjs'
import { UserError, checkFree } from './base.mjs'

// Only the existing scoped v1 contract is reachable, never cookie login, UI,
// bridge, device writes, update or token-management endpoints.
export class DesktopApi {
  constructor(manager) {
    const { config, stores, services } = manager
    const gate = services.mutationGate
    const protect = wrap => handler => wrap(async (req, res, next) => {
      if (manager.writing || manager.stopping) return res.status(409).json({ error: 'DESKTOP_BUSY' })
      manager.writing = true
      try {
        const port = Number(req.params.port)
        const changesPort = ['PUT','DELETE'].includes(req.method) && req.params.port
        const restore = /^\/api\/v1\/config\/apply\/?$/i.test(req.path)
        const bound = value => manager.devices.active.some(b => b.port === value) || stores.roxyStore.binding(value)
        if (changesPort && (!manager.allowedPort(port) || (req.method === 'PUT' && bound(port)))) return res.status(409).json({ error: 'PORT_NOT_AVAILABLE' })
        if (restore && (manager.devices.active.length || stores.roxyStore.bindings().length)) {
          return res.status(409).json({ error: 'ACTIVE_BINDINGS' })
        }
        if (changesPort && req.method === 'PUT' && req.body?.enabled !== false &&
            !(await manager.listeners()).some(p => p.port === port && p.enabled)) {
          try { await checkFree(port) } catch { return res.status(409).json({ error: 'PORT_IN_USE' }) }
        }
        await handler(req, res, next)
        manager.probes.clear()
      } finally { manager.writing = false }
    })
    const mutationGate = { ...gate, mutation: protect(gate.mutation), restore: protect(gate.restore) }
    this.app = createApp({ ...config, auth: { ...config.auth, configured: true } }, stores, { ...services, mutationGate })
  }

  async start() {
    if (this.server) return
    const server = createServer({headersTimeout:10000,requestTimeout:30000},(req, res) => {
      if (!req.url.startsWith('/api/v1/') || req.headers.origin || req.headers.cookie) {
        res.writeHead(403).end()
      } else if (!/^Bearer \S+$/i.test(req.headers.authorization || '')) {
        res.writeHead(401).end()
      } else this.app(req,res)
    })
    server.listen(29780, '127.0.0.1')
    try { await once(server,'listening') }
    catch { throw new UserError('本机端口 29780 不可用，自动化 API 保持关闭。') }
    this.server = server
  }

  async stop() {
    const server = this.server
    if (!server) return
    this.server = null
    await new Promise(resolve => {
      const deadline = setTimeout(() => server.closeAllConnections(), 35000)
      server.close(() => { clearTimeout(deadline); resolve() })
      server.closeIdleConnections()
    })
  }
}
