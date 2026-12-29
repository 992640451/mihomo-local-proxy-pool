import { randomUUID } from 'node:crypto'
import path from 'node:path'
import { DesktopManager as Base, UserError, requireValue } from './base.mjs'
import { resolveConfig } from './server/runtime/config.mjs'
import { openStores } from './server/runtime/stores.mjs'
import { createServices } from './server/runtime/services.mjs'
import { readJson, writeJson } from './server/updates/files.mjs'
import { endEmbeddedProxySession, startEmbeddedProxySession } from './server/embeddedCore.mjs'
import { SESSION_STRATEGY } from './server/proxySessionStore.mjs'
import { DesktopApi } from './api.mjs'
import { DesktopAccount } from './account.mjs'
import { rehearse } from './migration.mjs'
export { UserError }

export class DesktopManager extends Base {
  constructor(input) {
    super({ ...input, controllerPort: 29781, firstPort: 29600 })
    this.checking = input.checking === true
    this.account = new DesktopAccount(this.directory,this.masterKey)
    this.strategies = [...this.strategies, SESSION_STRATEGY]
    this.preferences = path.join(this.directory,'desktop.json')
    this.workspaces = []
    this.windows = []
    this.checks = []
  }

  async openData() {
    const o = this.options
    // Shared routes resolve their controller and file paths from the isolated
    // worker's environment. Never inherit the deployment profile or bridge.
    Object.assign(process.env, {
      PPM_PORTABLE:'1', SUBSCRIPTION_MODE:'native', EMBEDDED_CORE_ENABLED:'true',
      MIHOMO_CONFIG_PATH:this.source, EMBEDDED_CORE_STATE_PATH:o.statePath,
      EMBEDDED_CORE_CONFIG_PATH:o.configPath, EMBEDDED_CORE_HOST_CONFIG_PATH:o.configPath,
      EMBEDDED_CORE_CONTROLLER_URL:o.controllerUrl, EMBEDDED_CORE_CONTROLLER_ADDRESS:o.controllerAddress,
      EMBEDDED_CORE_SECRET:o.controllerSecret, EMBEDDED_CORE_LISTENER_HOST:o.listenerHost,
      EMBEDDED_CORE_PORT_RANGES:o.portRanges,
      SUBSCRIPTION_DB:path.join(this.directory,'subscriptions.sqlite'),
      AUTH_SESSION_DB:path.join(this.directory,'sessions.sqlite'),
    })
    this.config = resolveConfig({ ...process.env, ...this.account.env, SUBSCRIPTION_MASTER_KEY:this.masterKey })
    this.stores = openStores(this.config)
    this.store = this.stores.subscriptionStore
    this.services = await createServices(this.config,this.stores)
    this.services.deviceService = this.devices
    this.services.coreOptions.isPortBound = port =>
      this.devices.active.some(binding => binding.port === port) || Boolean(this.stores.roxyStore.binding(port))
    Object.assign(o, this.services.coreOptions)
    this.sessions = this.stores.proxySessionStore
    this.roxy = this.services.roxyService
    this.entries = this.services.entrySync
    this.subscriptions = this.services.subscriptionService
    this.api = new DesktopApi(this)
    this.settings = { api:false, theme:'system', ...await readJson(this.preferences) }
    // A browser or script left behind by a crash must never silently regain a route.
    for (const row of this.sessions.openSessions()) {
      this.sessions.save({ ...row, state:'recovery-required', error:'上次未正常退出，请结束旧会话。' })
    }
  }

  async start() {
    await super.start()
    if (this.checking) {
      this.stores.checkIntegrity()
      for (const store of [this.stores.proxySessionStore,this.stores.roxyStore]) {
        if (store.db.prepare('PRAGMA quick_check').get().quick_check !== 'ok') throw Error('Database check failed')
      }
      this.stores.roxyStore.config({secrets:true})
      return
    }
    if (this.settings.api) {
      try { await this.api.start() }
      catch (error) { this.apiError = error.message }
    }
    this.subscriptions.startScheduler()
    this.services.observationService.start()
    this.entries.start()
  }

  async snapshot() {
    const state = await super.snapshot()
    for (const pool of state.pools) {
      const current = this.sessions.current(pool.port)
      pool.session = current?.state || ''
      pool.sessionId = current?.sessionId || ''
      pool.sessionNode = current?.nodeName || ''
      pool.browser = this.stores.roxyStore.binding(pool.port)?.windowName || ''
      pool.browserState = this.roxy.binding(pool.port).run?.state || ''
    }
    const roxy = this.roxy.publicConfig()
    const entries = this.entries.subscriptions().map(sub => ({
      id:sub.id, name:state.subscriptions.find(s => s.id === sub.id)?.name, enabled:this.entries.settings(sub).enabled,
    }))
    const { enabled, intervalSeconds } = this.stores.observationStore.settings
    const result = {
      ...state, login:Boolean(this.account.env), theme:this.settings.theme, api:Boolean(this.api.server), apiError:this.apiError,
      checks:this.checks, scheduled:enabled, interval:intervalSeconds,
      tokens:this.stores.tokenStore.list().filter(t => !t.revokedAt && t.expiresAt > Date.now()),
      configured:roxy.configured, apiPort:roxy.apiPort, workspaces:this.workspaces, windows:this.windows,
      entries, entry:this.entry, report:this.report, once:this.once,
    }
    this.once = null
    return result
  }

  async inspectEntry(id) {
    const sub = this.entries.subscription(id)
    requireValue(sub, '未找到可观察的订阅。')
    const info = await this.entries.status(id)
    const plan = await this.entries.plan(sub)
    this.entry = { id, speed:info.speed, enabled:info.enabled, state:info.state, issue:info.issue, extra:info.extra,
      nodes:info.nodes.map(n => ({ id:n.id, name:n.name, bound:n.bindings.length > 0,
        observations:n.candidates.map(c => c.address + (c.verified ? ' 已验证' : ' 待验证')).join('、') })),
      revision:plan.revision, script:plan.script }
  }

  async diagnostics() {
    const result = await this.services.diagnosticService.run()
    this.checks = result.checks.map(c => ({ name:c.name, status:c.status }))
    for (const [name, store] of Object.entries(this.stores)) {
      if (!store?.db) continue
      const ok = store.db.prepare('PRAGMA quick_check').all().every(r => r.quick_check === 'ok')
      this.checks.push({name, status:ok ? 'ok' : 'error'})
    }
    for (const p of await this.listeners()) {
      if (!p.enabled) continue
      const ok = await this.devices.checkPort(p.port).then(() => true, () => false)
      this.checks.push({ name:'127.0.0.1:' + p.port, status:ok ? 'ok' : 'error' })
    }
    return this.checks.some(c => c.status !== 'ok') ? '存在需要检查的项目' : '所有检查通过'
  }

  async execute(input) {
    requireValue(!this.writing && !this.stopping, '自动化操作正在进行，请稍后重试。')
    this.writing = true
    try {
      return await this.services.mutationGate.runMutation(() => this.command(input))
    } finally { this.writing = false }
  }

  async command(input) {
    const { action, port, id } = input
    switch (action) {
      case 'savePool': case 'removePool':
        requireValue(!this.stores.roxyStore.binding(port), '请先解除浏览器绑定。')
        break
      case 'begin':
        await startEmbeddedProxySession(this.source,port,{ launchId:randomUUID(),profileId:'desktop' },this.options)
        this.probes.delete(port)
        return '会话已开始'
      case 'end':
        requireValue(this.sessions.current(port)?.sessionId === id, '会话已变更，请刷新。')
        await endEmbeddedProxySession(this.source,port,id,this.options)
        this.probes.delete(port)
        return '会话已结束，端口已拒绝转发'
      case 'probe':
        if ((await this.listeners()).find(p => p.port === port)?.strategy === SESSION_STRATEGY)
          requireValue(this.sessions.current(port)?.state === 'active', '请先开始会话。')
        break
      case 'roxyConnect':
        requireValue(!this.sessions.openSessions().length, '请先结束活动会话。')
        requireValue(Number(input.apiPort) === this.roxy.publicConfig().apiPort || input.apiKey?.trim(), '更换端口时请重新输入密钥。')
        this.workspaces = (await this.roxy.connect(input)).workspaces
        this.windows = []
        return '已连接 Roxy'
      case 'teams':
        this.workspaces = (await this.roxy.workspaces()).items
        this.windows = []
        return '已更新团队'
      case 'windows':
        this.windows = (await this.roxy.windows(input)).items.map(w => ({
          dirId:w.dirId, windowName:w.windowName, projectId:w.projectId, workspaceId:input.workspaceId,
        }))
        return this.windows.length ? '请选择窗口' : '该团队下没有窗口'
      case 'bind': {
        const window = this.windows.find(w => w.dirId === id && w.workspaceId === input.workspaceId)
        requireValue(window, '请重新加载窗口。')
        await this.roxy.saveBinding(port,{ ...window, syncProxy:input.syncProxy === true })
        return '已绑定浏览器'
      }
      case 'unbind':
        await this.roxy.deleteBinding(port)
        return '已解除浏览器绑定'
      case 'openBrowser':
        await this.roxy.start(port)
        return '已启动 Roxy 窗口，关闭窗口后自动结束会话'
      case 'entry':
      case 'saveEntry':
      case 'sample':
        if (action === 'saveEntry') {
          try { await this.entries.saveSettings(id,input) }
          catch { throw new UserError('无法保存，请检查观察范围、重复节点及采样状态。') }
        }
        if (action === 'sample') await this.entries.request(id,'manual')
        await this.inspectEntry(id)
        return '已更新入口观察状态'
      case 'api':
        if (input.enabled) await this.api.start()
        else await this.api.stop()
        this.settings.api = input.enabled
        this.apiError = ''
        await writeJson(this.preferences,this.settings)
        return input.enabled ? '已启用本机自动化 API' : '已关闭自动化 API'
      case 'token':
        this.once = this.stores.tokenStore.create(input).secret
        return '令牌仅显示一次'
      case 'revoke':
        requireValue(this.stores.tokenStore.revoke(id),'找不到此令牌。')
        return '令牌已撤销'
      case 'settings':
        requireValue(['system','light','dark'].includes(input.theme),'主题无效。')
        this.services.observationService.settings({enabled:input.scheduled,intervalSeconds:input.interval})
        this.settings.theme = input.theme
        await writeJson(this.preferences,this.settings)
        return '设置已保存'
      case 'diagnose': return this.diagnostics()
      case 'forget':
        await this.account.forget(this.stores.sessionStore)
        return '下次启动时需重新登录'
      case 'rehearse':
        this.report = ''
        try { this.report = await rehearse(this.directory) }
        catch (error) { throw new UserError('演练未完成，未切换数据。' + (error.safe || '请确认 Docker 正在运行、数据稳定并有足够磁盘空间。')) }
        return '迁移与回退演练完成'
    }
    const result = await super.execute(input)
    if (['savePool','removePool','import'].includes(action) || action.endsWith('Subscription')) this.entry = null
    return result
  }

  closeData() { this.stores?.close() }

  async stop() {
    this.stopping = true
    this.subscriptions?.stopScheduler()
    await this.api?.stop()
    await Promise.allSettled([this.services?.observationService.stop(), this.entries?.stop(),
      this.roxy?.stop(), this.subscriptions?.changeQueue])
    if (this.core.child) {
      for (const row of this.sessions.openSessions()) {
        await endEmbeddedProxySession(this.source,row.port,row.sessionId,this.options).catch(() => {})
      }
    }
    return super.stop()
  }
}
