import net from 'node:net'
import { performance } from 'node:perf_hooks'
import { probeProxyEgress } from '../server/egressProbe.mjs'

export const types = ['T4', 'T6', 'U4', 'U6', 'DNS']

export function summarize(samples, probes, faults, rounds) {
  const times = samples.map(item => item.ms).sort((a, b) => a - b)
  const percentile = p => times[Math.ceil(times.length * p) - 1] ?? null
  const passed = samples.filter(item => item.flags === '11111').length
  const counts = Object.fromEntries(types.map((key, i) => [key, samples.filter(item => item.flags[i] === '1').length]))
  return {
    rounds, received: samples.length, passed, counts,
    roundMs: { p50: percentile(.5), p95: percentile(.95), max: times.at(-1) ?? null },
    reconnects: samples.at(-1)?.reconnects ?? 0,
    faults: faults.length, recovered: faults.filter(f => f.recoveredMs != null).length,
    egress: probes.length, egressOk: probes.filter(p => p.ok).length,
    countries: [...new Set(probes.filter(p => p.ok).map(p => p.country))]
  }
}

export function createSession({ run, rounds, port, drops = [], probe = probeProxyEgress, onStart = () => {}, onProgress = () => {} }) {
  const samples = [], probes = [], faults = [], deviceProbes = []
  const seen = new Set(), replies = new Map(), connections = new Set()
  const interruptAt = new Set(drops)
  const started = performance.now()
  let readyAt, finishedAt
  const controller = new AbortController()
  const { promise, resolve, reject } = Promise.withResolvers()
  const server = net.createServer(socket => {
    connections.add(socket)
    socket.on('close', () => connections.delete(socket))
    socket.on('error', () => socket.destroy())
    socket.setTimeout(22000, () => socket.destroy())
    socket.setNoDelay(true)
    let buffer = '', busy = false
    socket.on('data', async chunk => {
      if (busy || chunk.length + buffer.length > 96) return socket.destroy()
      buffer += chunk.toString('ascii')
      if (!buffer.includes('\n')) return
      const line = buffer.slice(0, -1)
      buffer = ''
      const [key, n, kind, extra] = line.split(' ')
      const seq = Number(n)
      if (key !== run || extra !== undefined || !kind || !/^\d{1,3}$/.test(n) || seq > rounds) return socket.destroy()
      busy = true
      try {
        if (kind === 'U4' && readyAt && seq === samples.length + 1 && interruptAt.delete(seq)) {
          faults.push({ seq, at: Math.round(performance.now() - started) })
          return socket.destroy()
        }
        if (!replies.has(line)) replies.set(line, respond(seq, kind))
        const code = await replies.get(line)
        if (code == null) return socket.destroy()
        if (kind === 'U4') {
          const fault = faults.find(f => f.seq === seq)
          if (fault && fault.recoveredMs == null) fault.recoveredMs = Math.round(performance.now() - started) - fault.at
        }
        socket.write(line + ' ' + code + '\n', () => {
          if (kind === 'DONE') resolve()
        })
      } catch (error) {
        socket.destroy()
        reject(error)
      } finally { busy = false }
    })
  })

  async function respond(seq, kind) {
    if (kind === 'START' && seq === 0) {
      readyAt = performance.now()
      onStart()
      return '-'
    }
    if (!readyAt) return null
    if (kind === 'DONE' && samples.length === rounds && seq === rounds) {
      finishedAt = performance.now()
      return '-'
    }
    if (seq !== samples.length + 1) return null
    if (types.includes(kind)) {
      seen.add(kind)
      if (kind !== 'T4' || (seq !== 1 && seq !== rounds && seq % 10)) return '-'
      const start = performance.now()
      try {
        const result = await probe({
          host: '127.0.0.1', port, lookupUrl: 'https://ipwho.is/?fields=ip,country_code',
          timeoutMs: 4800, signal: controller.signal
        })
        if (!/^[A-Z]{2}$/.test(result.countryCode)) throw new Error('Invalid country')
        probes.push({ seq, ok: true, ms: Math.round(performance.now() - start), country: result.countryCode })
        return result.countryCode
      } catch {
        probes.push({ seq, ok: false, ms: Math.round(performance.now() - start) })
        return 'XX'
      }
    }
    const tls = /^H([A-Z]{2})-(\d{1,6})$/.exec(kind)
    if (tls) {
      if (deviceProbes.some(p => p.seq === seq)) return null
      deviceProbes.push({ seq, ok: tls[1] !== 'XX', country: tls[1], ms: Number(tls[2]) })
      return '-'
    }
    const match = /^S([01]{5})-(\d{1,6})-(\d{1,4})$/.exec(kind)
    if (!match || types.some((key, i) => match[1][i] === '1' && !seen.has(key))) return null
    samples.push({ seq, flags: match[1], ms: Number(match[2]), reconnects: Number(match[3]) })
    onProgress(seq)
    seen.clear()
    return '-'
  }
  return {
    server, done: promise, stop() {
      controller.abort()
      for (const socket of connections) socket.destroy()
      server.close()
    },
    report: () => ({
      complete: finishedAt != null, durationMs: readyAt ? Math.round((finishedAt ?? performance.now()) - readyAt) : null,
      port, summary: summarize(samples, probes, faults, rounds), samples, probes, deviceProbes, faults
    })
  }
}
