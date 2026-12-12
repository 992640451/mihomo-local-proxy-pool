import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { launch } from './runtime/application.mjs'
import { resolveConfig } from './runtime/config.mjs'

// Source and portable launchers share one instance. An import alone opens no databases.
let instance = null
let stopping = null

export async function startApplication(options) {
  if (stopping) await stopping
  if (!instance) {
    instance = launch(resolveConfig(), options).catch(error => {
      instance = null
      throw error
    })
  }
  return (await instance).started
}

export function stopApplication() {
  if (stopping) return stopping
  if (!instance) return Promise.resolve()
  stopping = instance.then(runtime => runtime.close()).finally(() => {
    instance = null
    stopping = null
  })
  return stopping
}

const isMain = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)
if (isMain) {
  await startApplication()
  const shutdown = async () => {
    try { await stopApplication(); process.exit(0) }
    catch (error) { console.error(error); process.exit(1) }
  }
  process.once('SIGINT', shutdown)
  process.once('SIGTERM', shutdown)
}
