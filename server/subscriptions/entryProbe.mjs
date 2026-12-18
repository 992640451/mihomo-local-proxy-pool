import { spawn } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { once } from 'node:events'
import { mkdtemp, rm, writeFile } from 'node:fs/promises'
import { createServer } from 'node:net'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { setTimeout as wait } from 'node:timers/promises'
import { ObservationController } from '../observability/controller.mjs'
import { verifyProxyPool } from '../egressProbe.mjs'
import { resolveRuntimePaths } from '../runtime/paths.mjs'
import { classifyCountry } from './regions.mjs'
import { isEntryAddress, isEntryNode } from './entrySource.mjs'

async function freePort() {
  const server = createServer().listen(0, '127.0.0.1')
  await once(server, 'listening')
  const { port } = server.address()
  await new Promise(resolve => server.close(resolve))
  return port
}

// Candidate probes run on loopback in a disposable core. No production controller,
// providers, listener definitions or config files are passed to this process.
async function isolatedProbe(raw, address, binary, checkExit) {
  if (!isEntryNode(raw) || !isEntryAddress(address) || (raw.network && raw.network !== 'tcp')) return false
  const dir = await mkdtemp(path.join(tmpdir(), 'ppm-entry-'))
  let child
  try {
    const endpoint = '127.0.0.1:' + await freePort()
    const port = checkExit ? await freePort() : null
    if (endpoint.endsWith(':' + port)) return false
    const secret = randomBytes(24).toString('hex')
    const proxy = { name: 'ppm-node-check', type: 'trojan', server: address, port: Number(raw.port),
      password: raw.password, sni: raw.sni, 'skip-cert-verify': raw['skip-cert-verify'] === true }
    await writeFile(path.join(dir, 'config.yaml'), JSON.stringify({
      ...(checkExit ? { 'mixed-port': port, 'allow-lan': false, 'bind-address': '127.0.0.1' } : {}),
      'external-controller': endpoint, secret, proxies: [proxy], rules: [checkExit ? 'MATCH,ppm-node-check' : 'MATCH,REJECT'],
    }), { mode: 0o600, flag: 'wx' })
    child = spawn(binary, ['-d', dir], { windowsHide: true, stdio: 'ignore' })
    await once(child, 'spawn')
    const controller = new ObservationController({ url: 'http://' + endpoint, secret, testUrl: 'https://www.gstatic.com/generate_204' })
    let ready = false
    for (let i = 0; i < 30; i++) {
      if (child.exitCode !== null) return false
      await wait(100)
      try { await controller.request('/version', { timeoutMs: 350 }); ready = true; break } catch {}
    }
    if (!ready || child.exitCode !== null) return false
    if (checkExit) {
      const result = await verifyProxyPool({ host: '127.0.0.1', port, attempts: 2, timeoutMs: 7000 })
      return verifiedExit(raw.name, result)
    }
    try {
      for (let i = 0; i < 2; i++) await controller.delay('check', { timeoutMs: 6000 })
    } catch { return false }
    return true
  } finally {
    if (child?.pid && child.exitCode === null && child.signalCode === null) {
      const closed = once(child, 'close')
      child.kill('SIGKILL')
      await closed
    }
    await rm(dir, { recursive: true, force: true })
  }
}

export function verifiedExit(name, result) {
  const expected = classifyCountry(name).code
  const country = result.samples[0]?.countryCode
  if (result.successes !== 2 || result.samples.length !== 2 || !country ||
      result.samples.some(s => !s.ok || s.countryCode !== country) ||
      (expected !== 'ZZ' && expected !== 'EU' && expected !== country)) return false
  return { country, latency: Math.round(result.samples.reduce((sum, s) => sum + s.latencyMs, 0) / 2) }
}

const probeBinary = () => process.env.PPM_MIHOMO_BINARY ||
  (process.platform === 'win32' ? resolveRuntimePaths().coreExecutable : '/usr/local/bin/ppm-probe')

export function probeEntry(raw, address, binary = probeBinary()) {
  return isolatedProbe(raw, address, binary, false)
}

export function verifyEntryExit(raw, address, binary = probeBinary()) {
  return isolatedProbe(raw, address, binary, true)
}
