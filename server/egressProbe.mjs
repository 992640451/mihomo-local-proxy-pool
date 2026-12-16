import { ProxyAgent, Socks5ProxyAgent, buildConnector, fetch as undiciFetch } from 'undici'

const regionNames = new Intl.DisplayNames(['zh-CN'], { type: 'region' })

export function normalizeEgressPayload(payload = {}) {
  if (payload.success === false) throw new Error(payload.message || '出口地理信息查询失败')
  const countryCode = String(payload.country_code || '').toUpperCase()
  const ip = String(payload.ip || '')
  if (!ip || !/^[A-Z]{2}$/.test(countryCode)) throw new Error('出口地理信息响应不完整')
  return {
    ip,
    countryCode,
    country: regionNames.of(countryCode) || String(payload.country || countryCode),
    region: String(payload.region || ''),
    city: String(payload.city || ''),
    flag: String(payload.flag?.emoji || ''),
  }
}

export async function probeProxyEgress({ host, port, protocol = 'Mixed', lookupUrl = process.env.EGRESS_LOOKUP_URL || 'https://ipwho.is/', timeoutMs = 10000, signal }) {
  const numericPort = Number(port)
  if (!host || !Number.isInteger(numericPort) || numericPort < 1 || numericPort > 65535) throw new Error('出口检测代理地址无效')
  const proxyHost = host.includes(':') && !host.startsWith('[') ? `[${host}]` : host
  const requestSignal = signal ? AbortSignal.any([signal, AbortSignal.timeout(timeoutMs)]) : AbortSignal.timeout(timeoutMs)
  const connector = buildConnector({ timeout: timeoutMs })
  const dispatcher = String(protocol).toUpperCase() === 'SOCKS5'
    ? new Socks5ProxyAgent(`socks5://${proxyHost}:${numericPort}`, { connect(options, callback) {
      const socket = connector(options, callback)
      // Abort the handshake socket too, not just the HTTP request waiting for it.
      const abort = () => socket.destroy(requestSignal.reason)
      requestSignal.addEventListener('abort', abort, { once: true })
      socket.once('close', () => requestSignal.removeEventListener('abort', abort))
      if (requestSignal.aborted) abort()
      return socket
    } })
    : new ProxyAgent(`http://${proxyHost}:${numericPort}`)
  const started = Date.now()
  try {
    const response = await undiciFetch(lookupUrl, { dispatcher, signal: requestSignal, headers: { Accept: 'application/json' } })
    if (!response.ok) throw new Error(`出口地理信息查询失败：HTTP ${response.status}`)
    let size = 0
    const chunks = []
    for await (const chunk of response.body) {
      size += chunk.length
      if (size > 65536) throw new Error('出口查询响应过大')
      chunks.push(chunk)
    }
    return { ...normalizeEgressPayload(JSON.parse(Buffer.concat(chunks).toString('utf8'))), latencyMs: Date.now() - started, checkedAt: new Date().toISOString() }
  } finally {
    await dispatcher.destroy()
  }
}

// Undici reports several network failures as "fetch failed". Keep the reason
// without forwarding socket addresses or certificate details to the UI.
function probeFailure(error) {
  const code = error.cause?.code || error.code
  if (code === 'ECONNRESET' || code === 'UND_ERR_SOCKET') return '出口连接被中断'
  if (code === 'ECONNREFUSED') return '代理拒绝连接'
  if (code === 'ENOTFOUND' || code === 'EAI_AGAIN') return '代理地址解析失败'
  if (error.name === 'TimeoutError' || code === 'ETIMEDOUT' || code === 'UND_ERR_CONNECT_TIMEOUT') return '出口请求超时'
  return error.message
}

export async function verifyProxyPool({ host, port, protocol = 'Mixed', attempts = 8, timeoutMs = 10000, signal, probe = probeProxyEgress }) {
  const numericAttempts = Number(attempts)
  if (!Number.isInteger(numericAttempts) || numericAttempts < 2 || numericAttempts > 20) throw new Error('轮询验证次数必须是 2–20 的整数')
  const samples = []
  for (let attempt = 1; attempt <= numericAttempts; attempt += 1) {
    signal?.throwIfAborted()
    const started = Date.now()
    try {
      const result = await probe({ host, port, protocol, timeoutMs, signal })
      samples.push({ attempt, ok: true, ...result })
    } catch (error) {
      signal?.throwIfAborted()
      samples.push({ attempt, ok: false, error: probeFailure(error), latencyMs: Date.now() - started, checkedAt: new Date().toISOString() })
    }
  }
  const successful = samples.filter(sample => sample.ok)
  const exits = new Map()
  for (const sample of successful) {
    const current = exits.get(sample.ip) || {
      ip: sample.ip, countryCode: sample.countryCode, country: sample.country, region: sample.region,
      city: sample.city, flag: sample.flag, count: 0, totalLatencyMs: 0,
    }
    current.count += 1
    current.totalLatencyMs += Number(sample.latencyMs || 0)
    exits.set(sample.ip, current)
  }
  const distribution = [...exits.values()].map(({ totalLatencyMs, ...exit }) => ({
    ...exit,
    averageLatencyMs: Math.round(totalLatencyMs / exit.count),
  }))
  return {
    host,
    port: Number(port),
    attempts: numericAttempts,
    successes: successful.length,
    failures: numericAttempts - successful.length,
    uniqueExitCount: distribution.length,
    distribution,
    samples,
    checkedAt: new Date().toISOString(),
  }
}
