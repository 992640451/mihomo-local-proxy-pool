import { deviceError } from './adb.mjs'

export const bridgePort = 45467

function bridgeTimeout(operation, args) {
  // The two APK installs can take 45 seconds each, plus device queries.
  if (operation === 'tunnel' && args[3] === 'prepare') return 165000
  if (operation === 'tunnel' || (operation === 'diagnose' && args[2] === 'lab')) return 120000
  return 35000
}

export class BridgeClient {
  constructor(token, url = `http://host.docker.internal:${bridgePort}/adb`) {
    this.token = token
    this.url = url
  }

  async request(operation, ...args) {
    let response, payload
    try {
      response = await fetch(this.url, {
        method: 'POST', redirect: 'error', signal: AbortSignal.timeout(bridgeTimeout(operation, args)),
        headers: { authorization: `Bearer ${this.token}`, 'content-type': 'application/json' },
        body: JSON.stringify({ operation, args }),
      })
      payload = await response.json()
    } catch {
      throw deviceError('电脑端 ADB 桥接暂时不可用，系统会继续重试。若长时间未恢复，可运行“打开管理页面.cmd”重启桥接。', 'BRIDGE_OFFLINE', 503)
    }
    if (!response.ok) throw deviceError(payload.message, payload.code, response.status)
    return payload.result
  }

  discover() { return this.request('discover') }
  poll(plan) { return this.request('entryWatch', plan) }
  selection() { return this.request('entrySelection') }
  address(query) { return this.request('entryAddress', query) }
  checkPort(port) { return this.request('checkPort', port) }
  getProxy(serial) { return this.request('getProxy', serial) }
  tunnel(serial, port, key, action) { return this.request('tunnel', serial, port, key, action) }
  diagnose(serial, port, mode) { return this.request('diagnose', serial, port, mode) }
  setProxy(serial, value) { return this.request('setProxy', serial, value) }
  reverseList(serial) { return this.request('reverseList', serial) }
  addReverse(serial, port, hostPort) { return this.request('addReverse', serial, port, hostPort) }
  removeReverse(serial, port) { return this.request('removeReverse', serial, port) }
  probe(serial, port) { return this.request('probe', serial, port) }
}
