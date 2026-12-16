import { spawn } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { once } from 'node:events'
import { mkdtemp, rm, writeFile } from 'node:fs/promises'
import { createServer } from 'node:net'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { setTimeout as wait } from 'node:timers/promises'
import { ObservationController } from '../observability/controller.mjs'
import { isEntryAddress, isEntryNode } from './entrySource.mjs'

async function freePort() {
  const server = createServer().listen(0, '127.0.0.1')
  await once(server, 'listening')
  const { port } = server.address()
  await new Promise(resolve => server.close(resolve))
  return port
}

// A private, short-lived core with no proxy listeners and no access to live
// configuration files through the subscription. Only copy supported node fields.
export async function probeEntry(raw, address, binary = process.env.PPM_MIHOMO_BINARY || '/usr/local/bin/ppm-probe') {
  if (!isEntryNode(raw) || !isEntryAddress(address) || (raw.network && raw.network !== 'tcp')) return false
  const dir = await mkdtemp(path.join(tmpdir(), 'ppm-entry-'))
  let child
  try {
    const endpoint = '127.0.0.1:' + await freePort()
    const secret = randomBytes(24).toString('hex')
    const proxy = { name: 'ppm-node-check', type: 'trojan', server: address, port: Number(raw.port),
      password: raw.password, sni: raw.sni, 'skip-cert-verify': raw['skip-cert-verify'] === true }
    await writeFile(path.join(dir, 'config.yaml'), JSON.stringify({
      'external-controller': endpoint, secret, proxies: [proxy], rules: ['MATCH,REJECT'],
    }), { mode: 0o600, flag: 'wx' })
    child = spawn(binary, ['-d', dir], { windowsHide: true, stdio: 'ignore' })
    await once(child, 'spawn')
    const controller = new ObservationController({ url: 'http://' + endpoint, secret, testUrl: 'https://www.gstatic.com/generate_204' })
    for (let i = 0; i < 30; i++) {
      if (child.exitCode !== null) return false
      await wait(100)
      try { await controller.request('/version', { timeoutMs: 350 }); break } catch {}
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
