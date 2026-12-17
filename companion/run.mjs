import { fileURLToPath } from 'node:url'
import { AdbClient } from '../server/devices/adb.mjs'
import { runLab } from './runner.mjs'

const [serial, portArg, count = '60'] = process.argv.slice(2)
const abort = new AbortController()
process.once('SIGINT', () => abort.abort())
process.once('SIGTERM', () => abort.abort())
const result = await runLab({
  serial, port: Number(portArg), rounds: Number(count),
  adb: new AdbClient(), signal: abort.signal, log: console.log
})
console.log(fileURLToPath(result.reportPath), result.summary, result.cleanup, { deviceHttps: result.deviceHttps })
if (!result.passed) process.exitCode = 1
