import { recordAudit } from '../audit/record.mjs'
import { apiError } from '../http/responses.mjs'

export function registerSubscriptionRoutes(app, {
  subscriptionService,
  subscriptionMode,
  embeddedCore,
  loadLiveCatalog,
  auditStore,
  mutationGate,
} = {}) {
  function unavailable(req, res) {
    return apiError(req, res, { status: 501, code: 'SUBSCRIPTIONS_DISABLED', message: '订阅管理功能未启用' })
  }

  app.get('/api/subscriptions/catalog', async (req, res) => {
    try { res.set('Cache-Control', 'no-store').json(await loadLiveCatalog()) }
    catch (error) { apiError(req, res, { status: 500, code: 'CATALOG_READ_FAILED', message: '订阅配置读取失败', error }) }
  })
  app.get('/api/subscriptions', (req, res) => {
    if (!subscriptionService) return unavailable(req, res)
    res.set('Cache-Control', 'no-store').json({ mode: subscriptionMode, subscriptions: subscriptionService.list() })
  })
  app.post('/api/subscriptions/preview', mutationGate.mutation(async (req, res) => {
    if (!subscriptionService) return unavailable(req, res)
    try { res.set('Cache-Control', 'no-store').json(await subscriptionService.preview({ url: req.body?.url, content: req.body?.content })) }
    catch (error) { apiError(req, res, { status: 400, code: 'SUBSCRIPTION_PREVIEW_FAILED', message: '订阅预览失败', error }) }
  }))
  app.post('/api/subscriptions', mutationGate.mutation(async (req, res) => {
    if (!subscriptionService) return unavailable(req, res)
    try {
      const result = await subscriptionService.create(req.body || {})
      recordAudit(auditStore, req, { action: 'subscription.create', targetType: 'subscription', targetId: result.id, message: `已导入订阅“${result.name}”`, metadata: { sourceType: result.sourceType, nodeCount: result.nodeCount } })
      res.status(201).set('Cache-Control', 'no-store').json(result)
    } catch (error) {
      recordAudit(auditStore, req, { action: 'subscription.create', outcome: 'failure', targetType: 'subscription', message: `订阅导入失败：${error.message}` })
      apiError(req, res, { status: 400, code: 'SUBSCRIPTION_IMPORT_FAILED', message: '订阅导入失败', error })
    }
  }))
  app.patch('/api/subscriptions/:id', mutationGate.mutation(async (req, res) => {
    if (!subscriptionService) return unavailable(req, res)
    try {
      const result = await subscriptionService.update(req.params.id, req.body || {})
      recordAudit(auditStore, req, { action: 'subscription.update', targetType: 'subscription', targetId: result.id, message: `已更新订阅“${result.name}”`, metadata: { enabled: result.enabled, priority: result.priority, refreshIntervalSeconds: result.refreshIntervalSeconds } })
      res.set('Cache-Control', 'no-store').json(result)
    } catch (error) {
      recordAudit(auditStore, req, { action: 'subscription.update', outcome: 'failure', targetType: 'subscription', targetId: req.params.id, message: `订阅更新失败：${error.message}` })
      apiError(req, res, { status: 400, code: 'SUBSCRIPTION_UPDATE_FAILED', message: '订阅更新失败', error })
    }
  }))
  app.post('/api/subscriptions/:id/refresh', mutationGate.mutation(async (req, res) => {
    if (!subscriptionService) return unavailable(req, res)
    try {
      const result = await subscriptionService.refresh(req.params.id)
      recordAudit(auditStore, req, { action: 'subscription.refresh', targetType: 'subscription', targetId: result.id, message: `已刷新订阅“${result.name}”`, metadata: { nodeCount: result.nodeCount } })
      res.set('Cache-Control', 'no-store').json(result)
    } catch (error) {
      recordAudit(auditStore, req, { action: 'subscription.refresh', outcome: 'failure', targetType: 'subscription', targetId: req.params.id, message: `订阅刷新失败：${error.message}` })
      apiError(req, res, { status: 400, code: 'SUBSCRIPTION_REFRESH_FAILED', message: '订阅刷新失败', error })
    }
  }))
  app.post('/api/subscriptions/refresh-all', mutationGate.mutation(async (req, res) => {
    if (!subscriptionService) return unavailable(req, res)
    try {
      const results = await subscriptionService.refreshAll()
      recordAudit(auditStore, req, { action: 'subscription.refreshAll', outcome: results.some(item => !item.ok) ? 'failure' : 'success', targetType: 'subscription', message: `批量刷新完成：${results.filter(item => item.ok).length}/${results.length} 成功`, metadata: { total: results.length, succeeded: results.filter(item => item.ok).length } })
      res.set('Cache-Control', 'no-store').json({ results })
    } catch (error) {
      recordAudit(auditStore, req, { action: 'subscription.refreshAll', outcome: 'failure', targetType: 'subscription', message: `批量刷新失败：${error.message}` })
      apiError(req, res, { status: 400, code: 'SUBSCRIPTIONS_REFRESH_FAILED', message: '订阅批量刷新失败', error })
    }
  }))
  app.delete('/api/subscriptions/:id', mutationGate.mutation(async (req, res) => {
    if (!subscriptionService) return unavailable(req, res)
    try {
      const canWritePorts = req.auth?.type !== 'token' || req.auth.scopes.includes('ports:write')
      await subscriptionService.remove(req.params.id, async nodeIds => {
        if (embeddedCore && canWritePorts) return
        const { listeners = [] } = await loadLiveCatalog()
        if (!listeners.some(pool => pool.nodeIds?.some(id => nodeIds.has(id)))) return
        if (!canWritePorts) throw Object.assign(new Error('清理代理池需要 ports:write 权限。'), { status: 403, code: 'INSUFFICIENT_SCOPE' })
        throw Object.assign(new Error('请先移除外部端口对该订阅的引用。'), { status: 409, code: 'SUBSCRIPTION_IN_USE' })
      })
      recordAudit(auditStore, req, { action: 'subscription.delete', targetType: 'subscription', targetId: req.params.id, message: '已删除订阅' })
      res.status(204).end()
    } catch (error) {
      recordAudit(auditStore, req, { action: 'subscription.delete', outcome: 'failure', targetType: 'subscription', targetId: req.params.id, message: `订阅删除失败：${error.message}` })
      apiError(req, res, { status: error.status || 400, code: error.code || 'SUBSCRIPTION_DELETE_FAILED', message: '订阅删除失败', error })
    }
  }))
}
