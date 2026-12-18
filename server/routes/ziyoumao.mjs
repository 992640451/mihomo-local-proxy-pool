import express from 'express'
import { recordAudit } from '../audit/record.mjs'
import { apiError } from '../http/responses.mjs'
import { clashAddress, createProfileTickets, loadZiyoumaoProfiles } from '../subscriptions/ziyoumao.mjs'
import { maskUrl } from '../subscriptions/store.mjs'
import { ziyoumaoDatabaseLimit } from '../../shared/ziyoumao.js'

export function registerZiyoumaoRoutes(app, { subscriptionService, auditStore, mutationGate, locate, entrySync }) {
  const tickets = createProfileTickets()
  const router = express.Router()
  app.use('/api/ziyoumao', router)
  router.use((req, res, next) => {
    res.set('Cache-Control', 'no-store')
    if (req.auth?.type !== 'session') return apiError(req, res, { status: 403, code: 'SESSION_REQUIRED', message: '请使用管理账号登录后再获取第三方代理软件订阅。' })
    if (!subscriptionService) return apiError(req, res, { status: 501, code: 'SUBSCRIPTIONS_DISABLED', message: '订阅管理功能未启用' })
    next()
  })

  const fail = (req, res, message, status = 400) => apiError(req, res, { status, code: 'ZIYOUMAO_FAILED', message })
  router.get('/entries', (req, res) => {
    const sources = entrySync?.subscriptions().map(sub => ({
      id: sub.id, nodeIds: entrySync.catalog.nodes(sub.id).map(n => n.id),
    })) || []
    res.json({ sources })
  })
  router.get('/entries/:id', async (req, res) => res.json({ sync: await entrySync?.status(req.params.id) || null }))
  router.get('/entries/:id/script', async (req, res) => {
    const sub = entrySync?.subscription(req.params.id)
    if (!sub?.enabled) return fail(req, res, '订阅不可用。', 404)
    const plan = await entrySync.plan(sub)
    if (plan.issue || plan.revision !== req.query.revision) return fail(req, res, plan.issue || '监控范围已变化，请刷新后重试。', 409)
    res.json({ revision: plan.revision, script: plan.script })
  })
  router.post('/entries/:id', mutationGate.mutation(async (req, res) => {
    const id = req.params.id
    const sub = entrySync?.subscription(id)
    if (!sub) return fail(req, res, '当前订阅不支持入口观察。', 404)
    if (entrySync.running) return fail(req, res, '正在检查入口，请稍后重试。', 409)
    if (typeof req.body?.enabled === 'boolean') {
      const { enabled, speed, extra } = req.body
      const previous = entrySync.settings(sub)
      try {
        await entrySync.saveSettings(id, { enabled, speed: speed ?? previous.speed, extra: extra ?? previous.extra })
      } catch (error) {
        return fail(req, res, error.code ? '无法保存入口观察设置。' :
          /^[\u4e00-\u9fff]/.test(error.message) ? error.message : '订阅或监控范围已变化，请刷新后重试。', 409)
      }
    } else if (req.body?.action === 'sync') await entrySync.request(id, 'manual')
    else return fail(req, res, '入口观察操作无效。')
    res.json({ sync: await entrySync.status(id) })
  }))
  router.post('/profiles', express.raw({ type: 'application/octet-stream', limit: ziyoumaoDatabaseLimit, inflate: false }), async (req, res) => {
    const manual = req.is('application/octet-stream')
    try {
      if (manual && !Buffer.isBuffer(req.body)) return fail(req, res, '请选择第三方代理软件数据库文件。')
      const profiles = await loadZiyoumaoProfiles(manual ? req.body : null, locate)
      if (!profiles.length) return fail(req, res, '没有找到可用的第三方代理软件订阅，请先在客户端登录并更新订阅。')
      res.json({ profiles: profiles.map(({ label, url }) => ({
        label, address: maskUrl(url), ticket: tickets.issue(req.auth.username, url),
      })) })
    } catch {
      return fail(req, res, manual ? '文件无法读取，请确认选择了第三方代理软件的 database.sqlite（最大 4 MB）。'
        : '未能读取第三方代理软件数据库，请先登录第三方代理软件，或手动选择 database.sqlite。')
    }
  })

  function selected(req, res, next) {
    req.profileUrl = tickets.resolve(req.auth.username, req.body?.ticket)
    if (!req.profileUrl) return fail(req, res, '配置已过期，请重新获取。', 409)
    next()
  }

  router.post('/preview', selected, async (req, res) => {
    try {
      const { nodeCount, sample } = await subscriptionService.preview({ url: req.profileUrl })
      res.json({ nodeCount, sample: sample.map(({ name }) => ({ name })) })
    } catch { fail(req, res, '已获取地址，但解析失败。请检查网络或在第三方代理软件中更新订阅后重试。') }
  })

  router.post('/copy', (req, res) => {
    const { id, ticket } = req.body || {}
    const url = id ? subscriptionService.remoteAddress(String(id)) : tickets.resolve(req.auth.username, ticket)
    if (!clashAddress(url)) return fail(req, res, '未找到第三方代理软件地址或配置已过期，请重新获取。', 409)
    recordAudit(auditStore, req, { action: 'subscription.copy', targetType: 'subscription', message: '获取第三方代理软件订阅地址用于复制' })
    res.json({ url })
  })

  router.post('/import', selected, mutationGate.mutation(async (req, res) => {
    const { id, name, priority, refreshIntervalSeconds } = req.body
    const url = req.profileUrl
    const action = id ? 'subscription.update' : 'subscription.create'
    try {
      let result
      if (id) {
        const expectedUrl = subscriptionService.remoteAddress(String(id))
        if (!clashAddress(expectedUrl)) return fail(req, res, '请选择已有的第三方代理软件订阅。')
        result = await subscriptionService.update(String(id), { url }, { expectedUrl })
      } else {
        result = await subscriptionService.create({ url, name: name || '第三方代理软件', priority, refreshIntervalSeconds })
      }
      recordAudit(auditStore, req, { action, targetType: 'subscription', targetId: result.id, message: id ? '已更新第三方代理软件订阅地址' : '已导入第三方代理软件订阅' })
      res.status(id ? 200 : 201).json(result)
    } catch (error) {
      recordAudit(auditStore, req, { action, targetType: 'subscription', outcome: 'failure', message: '第三方代理软件订阅操作失败' })
      if (/^该订阅地址已由|^该地址已由/.test(error.message)) return fail(req, res, '该地址已导入，请在现有订阅卡片中刷新。', 409)
      fail(req, res, id ? '更新未成功，原订阅已保留。请重新获取并检查节点。' : '导入未成功，请检查订阅内容和名称后重试。')
    }
  }))
}
