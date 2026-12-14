import { randomBytes, randomUUID } from 'node:crypto'
import { mkdir, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { run } from '../server/updates/process.mjs'
import { readJson, writeJson } from '../server/updates/files.mjs'

const projectRoot = process.cwd()
// Docker Desktop reports drive paths to the Windows client; the Linux worker
// needs the corresponding daemon path for subsequent Compose operations.
function daemonPath(value) {
  return /^[A-Za-z]:[\\/]/.test(value || '') ? `/run/desktop/mnt/host/${value[0].toLowerCase()}/${value.slice(3).replaceAll('\\', '/')}` : value
}
const baseArgs = ['compose']
let start = false
let updaterImage = 'proxy-port-manager-updater:1', buildUpdater = true
for (let index = 2; index < process.argv.length; index++) {
  if (process.argv[index] === '--start') {
    start = true
    continue
  }
  if (process.argv[index] === '--updater-image' && process.argv[index + 1]) {
    updaterImage = process.argv[++index]
    if (!/^[a-z0-9][a-z0-9._/:@-]*$/.test(updaterImage)) throw new Error('更新器镜像名称无效')
    buildUpdater = false
    continue
  }
  if (process.argv[index] !== '--compose-file' || !process.argv[index + 1]) throw new Error('用法：npm run updates:setup-docker -- [--compose-file compose.yaml] [--updater-image 本地镜像]')
  baseArgs.push('-f', path.resolve(process.argv[++index]))
}
const config = JSON.parse(await run('docker', [...baseArgs, 'config', '--format', 'json']))
const project = config.name
if (!/^[a-z0-9][a-z0-9_-]*$/.test(project || '') || !config.services?.['proxy-port-manager'] || !config.services?.['mihomo-core']) throw new Error('未识别到完整 Compose 部署')
const stateRoot = path.join(projectRoot, '.local', 'updater')
const shared = path.join(stateRoot, 'state'), control = path.join(stateRoot, 'control')
const configFile = path.join(control, 'deployment.compose.json')
const managedArgs = ['compose', '-p', project, '-f', configFile]
const waitArgs = ['--wait', '--wait-timeout', '90']
const appName = 'proxy-port-manager'
const coreName = 'mihomo-core'

async function startManaged() {
  const previous = await readJson(path.join(shared, 'heartbeat.json'))
  await run('docker', [...managedArgs, 'up', '-d', '--no-build', '--pull', 'never', '--no-deps', ...waitArgs, appName, 'updater'])
  if (start) {
    await run('docker', [...managedArgs, 'up', '-d', '--no-deps', '--no-recreate', '--pull', 'never', ...waitArgs, coreName])
  }
  await run('docker', [...managedArgs, 'exec', '-T', 'updater', 'docker', 'version', '--format', '{{.Server.Version}}'])
  for (let attempt = 0; attempt < 30; attempt++) {
    const heartbeat = await readJson(path.join(shared, 'heartbeat.json'))
    if (heartbeat?.protocol === 1 && heartbeat.at > (previous?.at || 0)) return
    await delay(500)
  }
  throw new Error('未收到独立更新器心跳，请检查 updater 日志和状态目录权限')
}

const existing = await readJson(path.join(control, 'deployment.json'))
if (await readJson(path.join(shared, 'pending.json'))) throw new Error('网页更新或恢复任务尚未完成，不能重新部署')
if (existing) {
  const saved = await readJson(configFile)
  if (!saved?.services?.updater || saved.name !== project || existing.project !== project) throw new Error('更新器登记与当前 Compose 项目不一致，请检查 .local/updater/control')
  // Apply password resets without overwriting the web-selected image or data mounts.
  const source = config.services[appName].environment
  const target = saved.services[appName].environment
  if (start && Number(source.AUTH_SESSION_VERSION) > Number(target.AUTH_SESSION_VERSION)) {
    for (const key of ['AUTH_USERNAME', 'AUTH_PASSWORD_SALT', 'AUTH_PASSWORD_SCRYPT', 'AUTH_SESSION_VERSION']) {
      if (!source[key]) throw new Error('管理凭据不完整，请检查 .env')
      target[key] = source[key]
    }
    await writeJson(configFile, saved)
  }
  await startManaged()
  console.log('已启动受管部署，保留网页更新选中的镜像和数据卷。')
  process.exit(0)
}
if (start) {
  console.log('正在启动管理器和 Mihomo，并为独立更新器接入 Docker socket…')
  await run('docker', [...baseArgs, 'up', '-d', '--no-recreate', ...waitArgs, appName, coreName], { timeout: 15 * 60 * 1000 })
}
await mkdir(shared, { recursive: true, mode: 0o700 })
await mkdir(control, { recursive: true, mode: 0o700 })
const mounts = [], restart = {}
for (const service of ['proxy-port-manager', 'mihomo-core']) {
  const id = await run('docker', [...baseArgs, 'ps', '-q', service])
  if (!/^[a-f0-9]{12,64}$/.test(id)) throw new Error('接入前请先正常启动两个服务')
  const [container] = JSON.parse(await run('docker', ['inspect', id]))
  if (container.Config.Labels?.['com.docker.compose.project'] !== project || container.Config.Labels?.['com.docker.compose.service'] !== service) throw new Error('Compose 项目身份不一致')
  for (const volume of config.services[service].volumes || []) {
    const actual = container.Mounts.find(mount => mount.Destination === volume.target)
    if (!actual || actual.Type !== volume.type) throw new Error('当前容器挂载与 Compose 配置不一致')
    if (volume.type === 'bind') volume.source = daemonPath(actual.Source)
    if (volume.type === 'volume' && config.volumes?.[volume.source]?.name !== actual.Name) {
      throw new Error('当前数据卷与 Compose 声明不同，请核对项目名和覆盖文件')
    }
  }
  restart[service] = config.services[service].restart || 'unless-stopped'
  config.services[service].image = container.Image
  delete config.services[service].build
  delete config.services[service].develop
  for (const mount of container.Mounts) {
    if (!mount.RW || mount.Destination === '/updates') continue
    if (!['volume', 'bind'].includes(mount.Type)) throw new Error('不支持的数据挂载类型')
    if (!mounts.some(item => item.Type === mount.Type && item.Source === mount.Source)) mounts.push(mount)
  }
}
if (!mounts.length) throw new Error('未识别到持久化数据卷')
const app = config.services['proxy-port-manager']
const expectedPaths = ['SUBSCRIPTION_DB', 'AUTH_SESSION_DB', 'AUDIT_DB', 'OBSERVABILITY_DB', 'API_TOKEN_DB', 'EMBEDDED_CORE_STATE_PATH', 'EMBEDDED_CORE_CONFIG_PATH']
for (const key of expectedPaths) {
  const value = app.environment?.[key]
  if (value && !mounts.some(mount => value === mount.Destination || value.startsWith(`${mount.Destination}/`))) throw new Error(`${key} 位于未登记的存储中，不能启用自动更新`)
}
if (buildUpdater) await run('docker', ['build', '-f', 'Dockerfile.updater', '-t', updaterImage, '.'], { cwd: projectRoot, timeout: 15 * 60 * 1000 })
await run('docker', ['image', 'inspect', updaterImage])
const socketGroup = (await run('docker', ['run', '--rm', '--entrypoint', 'node', '--mount', 'type=bind,source=/var/run/docker.sock,target=/var/run/docker.sock', updaterImage, '-e', "console.log(require('node:fs').statSync('/var/run/docker.sock').gid)"])).trim()
if (!/^\d+$/.test(socketGroup)) throw new Error('无法确定 Docker socket 访问组')
const probe = await run('docker', ['create', '--mount', `type=bind,source=${stateRoot},target=/owned`, updaterImage])
let daemonRoot
try {
  const [container] = JSON.parse(await run('docker', ['inspect', probe]))
  daemonRoot = daemonPath(container.Mounts.find(mount => mount.Destination === '/owned')?.Source)
} finally { await run('docker', ['rm', probe]) }
if (!daemonRoot?.startsWith('/')) throw new Error('Docker 未返回可供更新器使用的宿主绝对路径')
await run('docker', ['run', '--rm', '--entrypoint', 'node', '--mount', `type=bind,source=${daemonRoot},target=/owned,readonly`, updaterImage, '-e', "const fs=require('node:fs');for(const p of ['/owned/state','/owned/control'])if(!fs.statSync(p).isDirectory())process.exit(1)"])
const registration = { id: randomUUID(), mode: 'docker', project, roots: mounts.map((_, i) => `/managed/${i}`), restart }
await writeJson(path.join(shared, 'deployment.json'), { id: registration.id, mode: 'docker' })
try { await writeFile(path.join(shared, 'control.key'), randomBytes(32).toString('base64url'), { mode: 0o600, flag: 'wx' }) }
catch (error) { if (error.code !== 'EEXIST') throw error }
app.environment ||= {}
app.environment.PPM_UPDATE_DIR = '/updates'
app.volumes ||= []
app.volumes.push({ type: 'bind', source: `${daemonRoot}/state`, target: '/updates' })
config.volumes ||= {}
const managed = mounts.map((mount, index) => {
  if (mount.Type === 'volume') {
    const name = `updater-managed-${index}`
    config.volumes[name] = { name: mount.Name, external: true }
    return { type: 'volume', source: name, target: `/managed/${index}` }
  }
  return { type: 'bind', source: daemonPath(mount.Source), target: `/managed/${index}` }
})
config.services.updater = {
  image: updaterImage, container_name: `${project}-updater`, user: '1000:1000', group_add: [socketGroup],
  environment: { PPM_UPDATE_DIR: '/updates', PPM_UPDATE_DEPLOYMENT_FILE: '/registration/deployment.json' },
  volumes: [{ type: 'bind', source: `${daemonRoot}/state`, target: '/updates' }, { type: 'bind', source: `${daemonRoot}/control`, target: '/registration' }, { type: 'bind', source: '/var/run/docker.sock', target: '/var/run/docker.sock' }, ...managed],
  networks: app.networks || { default: null }, restart: 'unless-stopped', init: true, read_only: true, tmpfs: ['/tmp'],
  cap_drop: ['ALL'], security_opt: ['no-new-privileges:true'], logging: { driver: 'json-file', options: { 'max-size': '10m', 'max-file': '3' } },
}
await writeJson(configFile, config)
await run('docker', ['compose', '-p', project, '-f', configFile, 'config', '--quiet'])
await writeJson(path.join(control, 'deployment.json'), registration)
// Only the newly created updater directories are chowned; application data is untouched.
await run('docker', ['run', '--rm', '--user', '0', '--entrypoint', 'node', '--mount', `type=bind,source=${stateRoot},target=/owned`, updaterImage, '-e', "const fs=require('node:fs');function walk(p){for(const e of fs.readdirSync(p,{withFileTypes:true})){const f=p+'/'+e.name;if(e.isDirectory())walk(f);fs.chownSync(f,1000,1000)}fs.chownSync(p,1000,1000)}walk('/owned')"])
await startManaged()
console.log('网页更新器已接入，原数据卷及 Mihomo 容器已保留。')
console.log(`后续管理部署请使用：docker compose -p ${project} -f .local/updater/control/deployment.compose.json ...`)
