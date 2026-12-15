import { deviceError } from './adb.mjs'

export const bridgePort = 45467

export class BridgeClient {
  constructor(token, url = `http://host.docker.internal:${bridgePort}/adb`) {
    this.token = token
    this.url = url
  }

  async request(operation, ...args) {
    let response, payload
    try {
      response = await fetch(this.url, {
        method: 'POST', redirect: 'error', signal: AbortSignal.timeout(35000),
        headers: { authorization: `Bearer ${this.token}`, 'content-type': 'application/json' },
        body: JSON.stringify({ operation, args }),
      })
      payload = await response.json()
    } catch {
      throw deviceError('无法连接 ADB 桥接。请双击“打开管理页面.cmd”或在项目目录运行 node scripts/adb-bridge.mjs，再刷新设备。', 'BRIDGE_OFFLINE', 503)
    }
    if (!response.ok) throw deviceError(payload.message, payload.code, response.status)
    return payload.result
  }

  discover() { return this.request('discover') }
  checkPort(port) { return this.request('checkPort', port) }
  getProxy(serial) { return this.request('getProxy', serial) }
  setProxy(serial, value) { return this.request('setProxy', serial, value) }
  reverseList(serial) { return this.request('reverseList', serial) }
  addReverse(serial, port, hostPort) { return this.request('addReverse', serial, port, hostPort) }
  removeReverse(serial, port) { return this.request('removeReverse', serial, port) }
  probe(serial, port) { return this.request('probe', serial, port) }
}
