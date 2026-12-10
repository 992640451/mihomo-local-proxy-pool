import assert from 'node:assert/strict'
import { mkdir, readFile, readdir, stat, writeFile } from 'node:fs/promises'
import { randomUUID } from 'node:crypto'
import { pathToFileURL } from 'node:url'
import path from 'node:path'
import net from 'node:net'
import { once } from 'node:events'
import { argument } from './release-utils.mjs'
import { generateConfiguration } from './init.mjs'
import { run } from '../server/updates/process.mjs'
import { hashFile, readJson, writeJson } from '../server/updates/files.mjs'
import { verifyManifest, platformTarget, UPDATE_REPOSITORY } from '../server/updates/manifest.mjs'
import { generateKeyPairSync, sign } from 'node:crypto'
import { extractWindowsZip } from '../server/updates/windowsZip.mjs'

async function freePort() {
  const server = net.createServer().listen(0, '127.0.0.1')
  await once(server, 'listening')
  const port = server.address().port
  await new Promise(resolve => server.close(resolve))
  return port
}

async function unpack(archive, destination, historical = false) {
  await mkdir(destination, { recursive: true })
  if (process.platform === 'win32' && !historical) await extractWindowsZip(archive, destination)
  else if (process.platform === 'win32') await run(path.join(process.env.SystemRoot, 'System32', 'tar.exe'), ['-xf', archive, '-C', destination], { timeout: 120000 })
  else await run('tar', ['-xf', archive, '-C', destination], { timeout: 120000 })
  const entries = await readdir(destination, { withFileTypes: true })
  assert.equal(entries.length, 1, 'archive must contain one root')
  assert.ok(entries[0].isDirectory())
  return path.join(destination, entries[0].name)
}

// Exercise the updater shipped by the old release, with real portable processes.
// The only substituted step is fetching an unpublished candidate: its archive
// bytes and build identity are checked locally before it is handed to install.
export async function smokePortableUpgrade({ fromArchive, toArchive, directory }) {
  fromArchive = path.resolve(fromArchive); toArchive = path.resolve(toArchive); directory = path.resolve(directory)
  await mkdir(directory, { recursive: true })
  const suite = path.join(directory, `run-${randomUUID()}`)
  const originalEnvironment = { ...process.env }
  const essentials = Object.fromEntries(Object.entries(process.env).filter(([key]) => /^(path|systemroot|windir|comspec|pathext|temp|tmp|home|userprofile|localappdata|lang)$/i.test(key)))
  const evidence = { fromArchiveSha256: await hashFile(fromArchive), toArchiveSha256: await hashFile(toArchive), cases: [] }
  try {
    for (const failure of [null, 'install', 'verify']) {
      const caseRoot = path.join(suite, failure || 'success')
      // Historical bsdtar ZIPs may use a legacy filename encoding that .NET
      // cannot read. Extract the source bundle with its original system tool.
      const root = await unpack(fromArchive, path.join(caseRoot, 'old'), true)
      const node = path.join(root, 'runtime', process.platform === 'win32' ? 'node.exe' : 'node')
      const entry = path.join(root, 'app', 'scripts', 'launcher.mjs')
      const fromPackage = await readJson(path.join(root, 'app', 'package.json'))
      const controllerPort = await freePort(), managementPort = await freePort(), poolPort = await freePort()
      const dataDir = path.join(root, 'data'), updateDir = path.join(root, '.ppm-updates'), configFile = path.join(dataDir, 'config.env')
      await mkdir(dataDir)
      const credentials = generateConfiguration()
      await writeFile(configFile, credentials.content + `PPM_MANAGEMENT_PORT=${managementPort}\nPPM_CONTROLLER_PORT=${controllerPort}\n`)
      const env = { ...essentials, PPM_ROOT: root, PPM_PORTABLE: '1', PPM_MANAGEMENT_PORT: String(managementPort), PPM_CONTROLLER_PORT: String(controllerPort) }
      for (const key of Object.keys(process.env)) delete process.env[key]
      Object.assign(process.env, env)
      const base = `http://127.0.0.1:${managementPort}`
      let cookie, apiToken, subscriptionId, nodeId
      const request = async (route, { method = 'GET', body, token } = {}) => {
        const response = await fetch(`${base}/api${route}`, { method, headers: { ...(cookie ? { Cookie: cookie } : {}), ...(token ? { Authorization: `Bearer ${token}` } : {}), ...(body ? { 'Content-Type': 'application/json' } : {}) }, ...(body ? { body: JSON.stringify(body) } : {}), signal: AbortSignal.timeout(15000) })
        assert.ok(response.ok, `${route} returned ${response.status}`)
        if (route === '/auth/login') cookie = response.headers.get('set-cookie').split(';')[0]
        return response.status === 204 ? null : response.json()
      }
      const { PortableAdapter } = await import(pathToFileURL(path.join(root, 'app/server/updates/portable.mjs')))
      const { executeUpdate } = await import(pathToFileURL(path.join(root, 'app/server/updates/engine.mjs')))
      const { UpdateJobs } = await import(pathToFileURL(path.join(root, 'app/server/updates/jobs.mjs')))
      let adapter
      try {
        await run(node, [entry, 'start', '--background', '--no-open'], { env, timeout: 60000 })
        await request('/auth/login', { method: 'POST', body: { username: credentials.username, password: credentials.password, remember: true } })
        const subscription = await request('/subscriptions', { method: 'POST', body: { name: '升级验收样例', content: 'proxies:\n  - name: upgrade-fixture-node\n    type: ss\n    server: 192.0.2.1\n    port: 443\n    cipher: aes-128-gcm\n    password: synthetic-upgrade-fixture\n' } })
        subscriptionId = subscription.id
        const catalog = await request('/subscriptions/catalog'); nodeId = catalog.nodes[0].id
        await request(`/ports/${poolPort}`, { method: 'PUT', body: { nodeIds: [nodeId], protocol: 'Mixed', strategy: 'select' } })
        apiToken = (await request('/tokens', { method: 'POST', body: { name: '升级验收', scopes: ['read'] } })).secret
        // A disabled binding exercises persistence without touching real devices.
        const deviceState = { version: 1, bindings: { ['a'.repeat(24)]: { deviceId: 'a'.repeat(24), name: '离线验收样例', port: poolPort, devicePort: 27999, previousProxy: 'null', enabled: false, phase: 'disconnected', stable: true } } }
        await writeJson(path.join(dataDir, 'devices.json'), deviceState)
        const deployment = await readJson(path.join(updateDir, 'deployment.json'))
        adapter = new PortableAdapter(deployment, updateDir)
        const validateData = async version => {
          const runtime = await request('/runtime'); assert.equal(runtime.appVersion, version)
          assert.equal((await request('/auth/session')).authenticated, true)
          assert.equal((await request('/v1/runtime', { token: apiToken })).appVersion, version)
          const subscriptions = await request('/subscriptions'); assert.equal(subscriptions.subscriptions[0].id, subscriptionId)
          const current = await request('/subscriptions/catalog')
          assert.equal(current.nodes[0].id, nodeId)
          assert.ok(current.listeners.some(item => item.port === poolPort && item.nodeIds.includes(nodeId)))
          assert.equal(await readFile(configFile, 'utf8'), credentials.content + `PPM_MANAGEMENT_PORT=${managementPort}\nPPM_CONTROLLER_PORT=${controllerPort}\n`)
          assert.deepEqual(await readJson(path.join(dataDir, 'devices.json')), deviceState)
          assert.equal((await request(`/ports/${poolPort}/test`)).open, true)
        }
        const state = await readJson(path.join(root, 'app/build-info.json'))
        evidence.previousVersion = fromPackage.version
        const preparedRoot = await unpack(toArchive, path.join(caseRoot, 'candidate'))
        const target = await readJson(path.join(preparedRoot, 'app/build-info.json'))
        const targetPackage = await readJson(path.join(preparedRoot, 'app/package.json'))
        assert.equal(target.version, targetPackage.version)
        const manifest = { schemaVersion: 1, updaterProtocol: 1, repository: UPDATE_REPOSITORY, version: target.version, revision: target.revision, minVersion: fromPackage.version, maxVersion: fromPackage.version, portable: { [platformTarget()]: { url: `https://github.com/${UPDATE_REPOSITORY}/releases/download/v${target.version}/${path.basename(toArchive)}`, sha256: evidence.toArchiveSha256, bytes: (await stat(toArchive)).size } } }
        const keys = generateKeyPairSync('ed25519'), payload = Buffer.from(JSON.stringify(manifest))
        const envelope = { algorithm: 'ed25519', keyId: 'isolated-acceptance', payload: payload.toString('base64'), signature: sign(null, payload, keys.privateKey).toString('base64') }
        verifyManifest(envelope, { 'isolated-acceptance': keys.publicKey.export({ type: 'spki', format: 'pem' }) }, fromPackage.version)
        adapter.prepare = async (job, checkedManifest) => {
          assert.equal(await hashFile(toArchive), checkedManifest.portable[platformTarget()].sha256)
          job.prepared = preparedRoot
        }
        const install = adapter.install.bind(adapter), verify = adapter.verify.bind(adapter)
        adapter.install = async job => { await install(job); if (failure === 'install') { await writeFile(path.join(dataDir, 'failed-upgrade-only.txt'), 'partial migration'); throw new Error('验收：安装失败注入') } }
        adapter.verify = async (version, revision) => {
          const result = await verify(version, revision)
          if (version === target.version) {
            await validateData(version)
            assert.equal((await request('/devices')).bindings[0].name, '离线验收样例')
            if (failure === 'verify') {
              await writeFile(path.join(dataDir, 'failed-upgrade-only.txt'), 'failed verification')
              throw new Error('验收：新版本验证失败注入')
            }
          }
          return result
        }
        const jobs = new UpdateJobs(updateDir), job = await jobs.submit({ version: target.version, digest: 'isolated-local-candidate', envelope, currentVersion: fromPackage.version, idempotencyKey: randomUUID() })
        await executeUpdate({ job, jobs, adapter, manifest, directory: updateDir, countdownMs: 0 })
        assert.equal(job.state, failure ? 'rolled_back' : 'succeeded', `update state: ${job.state}; ${job.error || ''}`)
        assert.equal(job.actualVersion, failure ? fromPackage.version : target.version)
        if (failure) {
          assert.equal(job.actualRevision, state.revision)
          assert.equal(await readJson(path.join(updateDir, 'active-release.json')), null)
          assert.ok(!(await readdir(dataDir)).includes('failed-upgrade-only.txt'))
        } else assert.equal((await readJson(path.join(updateDir, 'active-release.json'))).version, target.version)
        await validateData(job.actualVersion)
        assert.equal(await readJson(path.join(updateDir, 'maintenance.json')), null)
        assert.equal(await readJson(path.join(updateDir, 'pending.json')), null)
        evidence.targetVersion = target.version
        evidence.cases.push({ failure: failure || 'none', state: job.state, actualVersion: job.actualVersion, sessionPreserved: true, apiTokenPreserved: true, encryptedSubscriptionReadable: true, portPoolPreserved: true, keysPreserved: true, deviceRecordPreserved: true, rollbackRemovedPartialWrites: Boolean(failure) })
        console.log(`${failure || 'success'}: ${job.state}, actual ${job.actualVersion}`)
      } finally {
        if (adapter) await adapter.stop()
        else await run(node, [entry, 'stop'], { env, timeout: 60000 }).catch(() => {})
      }
    }
    await writeJson(path.join(directory, 'evidence.json'), evidence)
    return evidence
  } finally {
    for (const key of Object.keys(process.env)) delete process.env[key]
    Object.assign(process.env, originalEnvironment)
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href) {
  await smokePortableUpgrade({ fromArchive: argument(process.argv, '--from-archive'), toArchive: argument(process.argv, '--to-archive'), directory: argument(process.argv, '--directory', '.local/portable-upgrade-smoke') })
}
