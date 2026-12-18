import { createServer } from 'node:http'
import { timingSafeEqual } from 'node:crypto'
import { AdbClient, deviceError } from './adb.mjs'
import { checkLocalPort } from './service.mjs'
import { validTunnelRequest } from './tunnel.mjs'

const poolPort = port => Number.isInteger(port) && port >= 17900 && port <= 17999
const devicePort = port => Number.isInteger(port) && port >= 27900 && port <= 27999

// Only accept the operations used by DeviceService. Never expose shell or command.
export function createBridgeServer(token, adb = new AdbClient(), checkPort = checkLocalPort, entrySource = null, collector = null) {
  if (!/^[a-f0-9]{64}$/.test(token || '')) throw new Error('请先运行 node scripts/adb-bridge.mjs --init')
  const authorization = Buffer.from(`Bearer ${token}`)
  let online = new Set()

  async function dispatch({ operation, args }) {
    const invalid = deviceError('不支持的桥接操作或参数。', 'INVALID_BRIDGE_OPERATION', 400)
    if (!Array.isArray(args)) throw invalid
    if (collector && operation === 'entryWatch' && args.length === 1) return collector.poll(args[0])
    if (entrySource && operation === 'entrySelection' && !args.length) return entrySource.selection()
    if (entrySource && operation === 'entryAddress' && args.length === 1) return entrySource.address(args[0])
    if (operation === 'discover') {
      const rows = await adb.discover()
      online = new Set(rows.filter(row => row.state === 'device').map(row => row.serial))
      return rows
    }
    if (operation === 'checkPort' && poolPort(args[0])) return checkPort(args[0])
    const [serial, port, hostPort] = args
    if (!online.has(serial)) throw invalid
    switch (operation) {
      case 'getProxy': return adb.getProxy(serial)
      case 'tunnel':
        if (args.length !== 4 || !validTunnelRequest(...args)) throw invalid
        return adb.tunnel(...args)
      case 'diagnose':
        if (args.length !== 3 || !poolPort(port) || !['compare','lab'].includes(args[2])) throw invalid
        return adb.diagnose(serial, port, args[2])
      case 'reverseList': return adb.reverseList(serial)
      case 'setProxy':
        if (typeof port !== 'string') throw invalid
        return adb.setProxy(serial, port)
      case 'addReverse':
        if (!devicePort(port) || !poolPort(hostPort)) throw invalid
        return adb.addReverse(serial, port, hostPort)
      case 'removeReverse':
        if (!devicePort(port)) throw invalid
        return adb.removeReverse(serial, port)
      case 'probe':
        if (!devicePort(port)) throw invalid
        return adb.probe(serial, port)
      default: throw invalid
    }
  }

  return createServer({ requestTimeout: 10000 }, async (req, res) => {
    function send(status, body) {
      res.writeHead(status, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' })
      res.end(JSON.stringify(body))
    }
    const supplied = Buffer.from(req.headers.authorization || '')
    if (req.method !== 'POST' || req.url !== '/adb' || req.headers.origin ||
        supplied.length !== authorization.length || !timingSafeEqual(supplied, authorization)) {
      return send(403, { code: 'BRIDGE_AUTH', message: '桥接认证失败，请核对桥接密钥并重启服务。' })
    }
    try {
      let body = ''
      req.setEncoding('utf8')
      for await (const chunk of req) {
        body += chunk
        if (body.length > 4096) return send(413, { code: 'BRIDGE_SIZE', message: '请求过大。' })
      }
      const result = await dispatch(JSON.parse(body))
      send(200, { result })
    } catch (error) {
      if (error.status) return send(error.status, { code: error.code, message: error.message })
      send(400, { code: 'BRIDGE_FAILED', message: '桥接请求失败，请检查设备并重试。' })
    }
  })
}
