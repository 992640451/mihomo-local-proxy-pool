import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { isEmbeddedCoreEnabled } from '../embeddedCore.mjs'

const root = fileURLToPath(new URL('../../', import.meta.url))

export function resolveConfig(env = process.env) {
  const authUser = env.AUTH_USERNAME || ''
  const authSalt = env.AUTH_PASSWORD_SALT || ''
  const authHash = env.AUTH_PASSWORD_SCRYPT || ''
  const authConfigured = Boolean(authUser && authSalt && authHash)
  const sessionIdleMs = Math.max(60, Number(env.AUTH_SESSION_IDLE_SECONDS || 7200)) * 1000
  const sessionAbsoluteMs = Math.max(300, Number(env.AUTH_SESSION_MAX_SECONDS || 28800)) * 1000
  const rememberedSessionIdleMs = Math.max(sessionIdleMs, Math.max(60, Number(env.AUTH_REMEMBER_IDLE_SECONDS || 2592000)) * 1000)
  const rememberedSessionAbsoluteMs = Math.max(sessionAbsoluteMs, Math.max(300, Number(env.AUTH_REMEMBER_MAX_SECONDS || 2592000)) * 1000)
  const sessionTouchMs = Math.max(1, Number(env.AUTH_SESSION_TOUCH_SECONDS || 300)) * 1000
  const subscriptionMode = String(env.SUBSCRIPTION_MODE || 'legacy').toLowerCase()
  const subscriptionDbFile = env.SUBSCRIPTION_DB || '/data/subscriptions.sqlite'
  const sessionDbFile = env.AUTH_SESSION_DB || ':memory:'
  const persistentRoot = [subscriptionMode !== 'legacy' ? subscriptionDbFile : null, sessionDbFile].find(value => value && value !== ':memory:')
  const dataDir = persistentRoot && path.dirname(path.resolve(persistentRoot))
  const database = name => dataDir ? path.join(dataDir, name) : ':memory:'
  const localDir = path.join(root, '.local')
  const stateFile = env.EMBEDDED_CORE_STATE_PATH
  const beside = (file, name) => path.join(path.dirname(path.resolve(file || '/data/embedded-core.json')), name)
  const masterKey = env.SUBSCRIPTION_MASTER_KEY || env.EMBEDDED_CORE_SECRET || authHash
  const deploymentMode = env.PPM_PORTABLE === '1' ? 'portable' : env.NODE_ENV === 'production' ? 'container' : 'source'

  return {
    root, deploymentMode, subscriptionMode,
    adbBridgeToken: deploymentMode === 'container' ? env.PPM_ADB_BRIDGE_TOKEN : undefined,
    embeddedCore: isEmbeddedCoreEnabled(env),
    host: env.APP_HOST || '127.0.0.1',
    port: Number(env.PORT || 4180),
    probeHost: env.PROBE_HOST || '127.0.0.1',
    roxyHost: env.ROXY_API_HOST || (deploymentMode === 'container' ? 'host.docker.internal' : '127.0.0.1'),
    origin: { allowedOrigins: env.APP_ALLOWED_ORIGINS || '', trustProxy: env.APP_TRUST_PROXY === 'true' },
    auth: {
      configured: authConfigured, username: authUser, passwordSalt: authSalt, passwordHash: authHash,
      sessionIdleMs, sessionAbsoluteMs, rememberedSessionIdleMs, rememberedSessionAbsoluteMs,
      cookieSecure: env.AUTH_COOKIE_SECURE === 'true',
    },
    sessionTouchMs,
    sessionVersion: env.AUTH_SESSION_VERSION || '1',
    files: {
      subscriptions: subscriptionMode !== 'legacy' ? subscriptionDbFile : null,
      sessions: sessionDbFile,
      audit: env.AUDIT_DB || database('audit.sqlite'),
      observations: env.OBSERVABILITY_DB || database('observability.sqlite'),
      tokens: env.API_TOKEN_DB || database('api-tokens.sqlite'),
      // Proxy sessions follow the core; browser bindings follow the application database.
      proxySessions: env.PROXY_SESSION_DB || beside(stateFile || persistentRoot, 'proxy-sessions.sqlite'),
      browser: env.BROWSER_INTEGRATION_DB || beside(persistentRoot || stateFile, 'browser-integrations.sqlite'),
      devices: env.PPM_DEVICE_STATE_PATH || path.join(dataDir || localDir, 'devices.json'),
      stateFile,
    },
    updateDirectory: env.PPM_UPDATE_DIR || (dataDir ? path.join(dataDir, '.updates') : path.join(localDir, 'updates')),
    audit: {
      retentionDays: Number(env.AUDIT_RETENTION_DAYS || 30),
      maxEvents: Number(env.AUDIT_MAX_EVENTS || 10000),
    },
    masterKey,
    browserKey: env.BROWSER_INTEGRATION_MASTER_KEY || masterKey,
    legacySource: env.SUBSCRIPTION_LEGACY_SOURCE,
    fetchOptions: {
      timeoutMs: Number(env.SUBSCRIPTION_FETCH_TIMEOUT_MS || 20000),
      maxBytes: Number(env.SUBSCRIPTION_MAX_BYTES || 5 * 1024 * 1024),
      allowPrivateNetworks: env.SUBSCRIPTION_ALLOW_PRIVATE_NETWORKS === 'true',
      userAgent: env.SUBSCRIPTION_USER_AGENT || 'mihomo/1.19.28',
      dohUrls: String(env.SUBSCRIPTION_DOH_URLS || '').split(',').map(value => value.trim()).filter(Boolean),
      dohTimeoutMs: Number(env.SUBSCRIPTION_DOH_TIMEOUT_MS || 5000),
    },
  }
}
