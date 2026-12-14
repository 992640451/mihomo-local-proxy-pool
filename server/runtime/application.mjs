import { once } from 'node:events'
import { createApp } from '../http/app.mjs'
import { createBackgroundTasks } from './background.mjs'
import { openStores } from './stores.mjs'
import { createServices } from './services.mjs'

export async function launch(config, { host = config.host, port = config.port } = {}) {
  const stores = openStores(config)
  let server, background

  async function close() {
    // Drain HTTP handlers while their dependencies are still available.
    try {
      if (server?.listening) {
        await new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve()))
      }
    } finally {
      try { await background?.stop() }
      finally { stores.close() }
    }
  }

  try {
    const services = await createServices(config, stores)
    const app = createApp(config, stores, services)
    await services.prepareCore()
    server = app.listen(port, host)
    await once(server, 'listening')
    background = createBackgroundTasks(services)
    await background.start()
    const actualPort = server.address().port
    console.log('subscription API listening at http://' + host + ':' + actualPort)
    return { started: { app, server, host, port: actualPort }, close }
  } catch (error) {
    try { await close() }
    catch (cleanup) { throw new AggregateError([error, cleanup], '服务启动及清理失败') }
    throw error
  }
}
