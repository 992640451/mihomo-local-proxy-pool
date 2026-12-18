import { randomBytes } from 'node:crypto'
import { createServer, get } from 'node:http'
import { connect, createServer as createTcpServer } from 'node:net'
import { once } from 'node:events'
import { mkdir, writeFile, stat, rename } from 'node:fs/promises'
import { createInterface } from 'node:readline'
import { fileURLToPath } from 'node:url'
import path from 'node:path'
import { CoreSupervisor } from './coreSupervisor.mjs'

// No deployment environment, subscription store or network discovery in the M0 profile.
const root = fileURLToPath(new URL('../', import.meta.url))
const dataDir = path.join(root, 'profile', 'core')
const logFile = path.join(root, 'profile', 'mihomo.log')
const host = '127.0.0.1'
const originPort = 29473, controllerPort = 29474, proxyPort = 29475
const endpoint = host + ':' + proxyPort
const secret = randomBytes(32).toString('hex')
const challenge = '/' + randomBytes(16).toString('hex')
const proof = randomBytes(16).toString('hex')
const pipeName = process.argv[2]
if (!/^PPM-M0-[0-9a-f]{32}$/.test(pipeName)) throw new Error('Start from ProxyPortManager.exe')
const pipe = connect('\\\\.\\pipe\\' + pipeName)
const origin = createServer((req, res) => {
  if (req.method !== 'GET' || req.url !== challenge) return res.writeHead(404).end()
  res.writeHead(200, { 'Content-Type': 'text/plain', Connection: 'close' }).end(proof)
})
let stopping = false
const core = new CoreSupervisor({
  executable: path.join(root, 'runtime', 'mihomo.exe'), dataDir, logFile,
  controllerUrl: 'http://' + host + ':' + controllerPort, secret,
  onExit: () => fail('Mihomo 意外退出，请重新启动测试池。'),
})

function send(event, fields = {}) {
  if (pipe.writable) pipe.write(JSON.stringify({ event, ...fields }) + '\n')
}

async function stop(exitCode = 0) {
  if (stopping) return
  stopping = true
  origin.close()
  origin.closeAllConnections()
  try { await core.stop() } finally {
    pipe.end(() => process.exit(exitCode))
    setTimeout(() => process.exit(exitCode), 500).unref()
  }
}

function fail(message) {
  if (stopping) return
  send('error', { message })
  void stop(1)
}

async function listen(server, port) {
  try {
    server.listen(port, host)
    await once(server, 'listening')
  } catch {
    throw new Error('无法监听本机端口 ' + port + '，请检查占用后重试。')
  }
}

async function checkPort(port) {
  const socket = createTcpServer()
  await listen(socket, port)
  await new Promise(resolve => socket.close(resolve))
}

function probe() {
  const started = performance.now()
  return new Promise((resolve, reject) => {
    const destination = host + ':' + originPort
    const request = get({
      host, port: proxyPort, agent: false, signal: AbortSignal.timeout(3000),
      path: 'http://' + destination + challenge, headers: { Host: destination },
    }, response => {
      let body = ''
      response.setEncoding('utf8')
      response.on('error', reject)
      response.on('data', chunk => {
        body += chunk
        if (body.length > 128) response.destroy(new Error('Invalid probe'))
      })
      response.on('end', () => {
        if (response.statusCode !== 200 || body !== proof) reject(new Error('Invalid probe'))
        else resolve(Math.max(1, Math.round(performance.now() - started)))
      })
    })
    request.on('error', reject)
  })
}

let probing = false
async function verify() {
  if (stopping || probing) return
  probing = true
  try {
    const status = await core.status()
    if (!status.reachable || !core.child) throw new Error('Core unavailable')
    const latency = await probe()
    if (!stopping) send('ready', { endpoint, version: status.version, latency, corePid: core.child.pid })
  } catch {
    fail('本机回环检测失败，请检查测试池后重试。')
  } finally { probing = false }
}

async function start() {
  await mkdir(dataDir, { recursive: true })
  if ((await stat(logFile).catch(() => null))?.size > 512 * 1024) await rename(logFile, logFile + '.1')
  await listen(origin, originPort)
  await checkPort(controllerPort)
  await checkPort(proxyPort)
  if (stopping) return
  // The test pool can reach only the loopback challenge endpoint. No DNS or remote nodes.
  const config = {
    'allow-lan': false, mode: 'rule', ipv6: false, 'log-level': 'warning',
    'external-controller': host + ':' + controllerPort, secret,
    listeners: [{ name: 'M0-Loopback', type: 'mixed', listen: host, port: proxyPort, udp: false }],
    rules: ['AND,((IP-CIDR,127.0.0.1/32,no-resolve),(DST-PORT,' + originPort + ')),DIRECT', 'MATCH,REJECT'],
  }
  await writeFile(path.join(dataDir, 'config.yaml'), JSON.stringify(config, null, 2))
  if (stopping) return
  await core.start()
  await verify()
}

pipe.on('error', () => stop(1))
pipe.on('close', () => stop(1))
pipe.once('connect', () => {
  const commands = createInterface({ input: pipe })
  let started = false
  commands.on('line', cmd => {
    // The host must have accepted this pipe and verified our PID before startup
    // can report a conflict and immediately close the connection.
    if (cmd === 'start' && !started && !stopping) {
      started = true
      start().catch(err => fail(err.message.startsWith('无法监听') ? err.message : '内核启动失败，请检查测试目录中的 mihomo.log。'))
    }
    if (cmd === 'stop') void stop()
    if (cmd === 'probe') void verify()
  })
})
