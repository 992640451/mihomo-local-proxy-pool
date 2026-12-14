import { AuditStore } from '../audit/store.mjs'
import { createCredentialVersion, SessionStore } from '../sessionStore.mjs'
import { ProxySessionStore } from '../proxySessionStore.mjs'
import { SubscriptionStore } from '../subscriptions/store.mjs'
import { ObservationStore } from '../observability/store.mjs'
import { ApiTokenStore } from '../automation/tokenStore.mjs'
import { RoxyIntegrationStore } from '../browser/roxyStore.mjs'

// Own each handle as soon as its constructor returns, including during partial startup.
export function openStores(config) {
  const { files, auth, browserKey } = config
  const credentialVersion = createCredentialVersion(auth.username, auth.passwordHash, config.sessionVersion)
  const opened = []
  function own(store) {
    opened.push(store)
    return store
  }
  function close() {
    const errors = []
    while (opened.length) {
      try { opened.pop().close() } catch (error) { errors.push(error) }
    }
    if (errors.length) throw new AggregateError(errors, '关闭数据库失败')
  }

  try {
    const proxySessionStore = config.embeddedCore ? own(new ProxySessionStore({ filename: files.proxySessions })) : null
    const roxyStore = browserKey.length >= 16 ? own(new RoxyIntegrationStore({ filename: files.browser, masterKey: browserKey })) : null
    const tokenStore = own(new ApiTokenStore({ filename: files.tokens, credentialVersion }))
    const observationStore = own(new ObservationStore({ filename: files.observations }))
    const auditStore = own(new AuditStore({ filename: files.audit, ...config.audit }))
    const sessionStore = own(new SessionStore({
      filename: files.sessions, credentialVersion, touchIntervalMs: config.sessionTouchMs,
      idleMs: auth.sessionIdleMs, absoluteMs: auth.sessionAbsoluteMs,
    }))
    const subscriptionStore = files.subscriptions
      ? own(new SubscriptionStore({ filename: files.subscriptions, masterKey: config.masterKey }))
      : null

    function checkIntegrity() {
      for (const store of [subscriptionStore, sessionStore, tokenStore, auditStore, observationStore]) {
        store?.health()
        if (store?.db && store.db.prepare('PRAGMA quick_check').all().some(row => Object.values(row)[0] !== 'ok')) {
          throw new Error('数据库完整性校验失败')
        }
      }
      subscriptionStore?.exportRecovery()
    }

    return {
      proxySessionStore, roxyStore, tokenStore, observationStore, auditStore, sessionStore, subscriptionStore,
      checkIntegrity, close,
    }
  } catch (error) {
    try { close() } catch (cleanup) { throw new AggregateError([error, cleanup], '打开及清理数据库失败') }
    throw error
  }
}
