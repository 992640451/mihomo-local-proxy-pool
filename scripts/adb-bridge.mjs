import { randomBytes } from 'node:crypto'
import { readFile, appendFile } from 'node:fs/promises'
import { parseEnv } from 'node:util'
import { bridgePort } from '../server/devices/bridge.mjs'
import { createBridgeServer } from '../server/devices/bridgeServer.mjs'

const file = new URL('../.env', import.meta.url)
const { PPM_ADB_BRIDGE_TOKEN: token } = parseEnv(await readFile(file, 'utf8'))
if (process.argv.includes('--init')) {
  if (!token) await appendFile(file, `\nPPM_ADB_BRIDGE_TOKEN=${randomBytes(32).toString('hex')}\n`)
  console.log('桥接密钥已配置。请启动桥接服务并运行 npm run docker:update。')
} else {
  const server = createBridgeServer(token)
  server.listen(bridgePort, '127.0.0.1', () => console.log(`ADB 桥接已启动 127.0.0.1:${bridgePort}`))
}
