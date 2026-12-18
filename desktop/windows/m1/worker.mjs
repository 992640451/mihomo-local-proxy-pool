import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { connect } from 'node:net'
import { createInterface } from 'node:readline'
import { DesktopManager, UserError } from './manager.mjs'

const pipeName = process.argv[2]
if (!/^PPM-M[123]-[0-9a-f]{32}$/.test(pipeName)) throw new Error('Start from ProxyPortManager.exe')
const root = fileURLToPath(new URL('../', import.meta.url))
const system = path.join(process.env.SystemRoot, 'System32')
process.env.PATH = [system, path.join(system, 'WindowsPowerShell', 'v1.0'), path.join(system, 'Wbem')].join(';')
const pipe = connect('\\\\.\\pipe\\' + pipeName)
let manager
let ready = false
let stopping = false
let queue = Promise.resolve()

function reply(data) {
  if (pipe.writable) pipe.write(JSON.stringify(data) + '\n')
}

function explain(error, action) {
  if (error.code === 'NO_ALTERNATIVE_NODE' || error.code?.startsWith('PROXY_SESSION_')) return error.message
  if (error.code?.startsWith('ROXY_')) return 'Roxy 操作失败，请检查本机 API、密钥、窗口和会话状态。'
  if (error instanceof UserError || error.code?.startsWith('DEVICE_') || error.code?.startsWith('ADB_')) return error.message
  if (action === 'probe') return '无法通过代理查询出口，请检查节点或网络。'
  if (action === 'start') return '桌面版初始化失败，请检查本机数据、文件权限及内核。'
  if (action === 'import' || action === 'refreshSubscription') {
    if (/^YAML 解析失败|^订阅内容缺少|^订阅没有可用|^该订阅地址已由/.test(error.message)) return error.message
    return '导入或刷新失败，请检查地址、订阅格式和节点兼容性。'
  }
  return '操作失败，请检查配置后重试。'
}

async function shutdown(fatal) {
  if (stopping) return
  stopping = true
  let pending = 0
  try { pending = await manager?.stop() || 0 } catch { fatal ||= '清理未完成，下次启动时将重试。' }
  reply({ event: fatal ? 'fatal' : 'stopped', error: fatal, pending })
  pipe.end(() => process.exit(fatal ? 1 : 0))
  setTimeout(() => process.exit(1), 800).unref()
}

async function handle(input) {
  if (stopping) return
  const { action } = input
  if (action === 'stop') return shutdown()
  if (action === 'start' && !manager) {
    manager = new DesktopManager({
      directory: input.directory, masterKey: input.key, readOnlyDevices: input.verify,
      checking: input.checking === true && input.verify === true,
      executable: path.join(root, 'runtime', 'mihomo.exe'),
      onExit: () => enqueue(() => shutdown('Mihomo 意外退出，请重启内核。')),
    })
  }
  if (!ready) {
    if (manager.account && !await manager.account.authorize(input))
      return reply({event:'login',error:action === 'login' ? '账号或密码不正确。' : ''})
    await manager.start()
    if (manager.checking) return shutdown()
    ready = true
    return reply({event:'state',action:'start',message:'',error:'',...await manager.snapshot()})
  }
  let message = '', error = ''
  try {
    message = await manager.execute(input)
  } catch (cause) { error = explain(cause, action) }
  reply({ event: 'state', action, message, error, ...await manager.snapshot() })
}

function enqueue(work) {
  queue = queue.then(work).catch(error => shutdown(explain(error, 'start')))
}

pipe.on('error', () => enqueue(() => shutdown()))
pipe.on('close', () => enqueue(() => shutdown()))
createInterface({ input: pipe }).on('line', line => enqueue(() => handle(JSON.parse(line))))
