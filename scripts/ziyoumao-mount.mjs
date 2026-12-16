import { existsSync, readFileSync } from 'node:fs'
import { parseEnv } from 'node:util'
import { fileURLToPath } from 'node:url'
import { readJson, writeJson } from '../server/updates/files.mjs'
import { containerDatabase, findZiyoumaoDatabase } from '../server/subscriptions/ziyoumaoPaths.mjs'

// The updater also runs Compose inside Linux, so it needs daemon-side paths.
export function daemonPath(value) {
  return /^[A-Za-z]:[\\/]/.test(value || '') ? '/run/desktop/mnt/host/' + value[0].toLowerCase() + '/' + value.slice(3).replaceAll('\\', '/') : value
}

function hostDatabase() {
  const settings = existsSync('.env') ? parseEnv(readFileSync('.env', 'utf8')) : {}
  const override = process.env.PPM_ZIYOUMAO_DB ?? settings.PPM_ZIYOUMAO_DB
  if (process.platform !== 'win32' && !override) return undefined
  return findZiyoumaoDatabase({ ...process.env, PPM_ZIYOUMAO_DB: override })
}

export function syncZiyoumaoMount(app, database = hostDatabase()) {
  if (database === undefined) return false
  const previous = app.volumes?.find(v => v.target === containerDatabase)
  const source = database && daemonPath(database)
  if (!previous && !source) return false
  if (source && previous?.source === source && previous.type === 'bind' && previous.read_only && previous.bind?.create_host_path === false) return false
  app.volumes = (app.volumes || []).filter(v => v.target !== containerDatabase)
  if (source) app.volumes.push({
    type: 'bind', source, target: containerDatabase, read_only: true, bind: { create_host_path: false },
  })
  return true
}

// The Windows launcher uses a saved deployment instead of the source Compose file.
if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const file = '.local/updater/control/deployment.compose.json'
  const saved = await readJson(file)
  if (syncZiyoumaoMount(saved.services['proxy-port-manager'])) {
    await writeJson(file, saved)
    process.exitCode = 10
  }
}
