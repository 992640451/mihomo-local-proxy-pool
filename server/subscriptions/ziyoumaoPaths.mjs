import { statSync } from 'node:fs'
import path from 'node:path'

export const containerDatabase = '/imports/ziyoumao/database.sqlite'

// The client stores its profile under the current user's data directory,
// independently of the drive or directory containing the executable.
export function findZiyoumaoDatabase(env = process.env, platform = process.platform) {
  const custom = env.PPM_ZIYOUMAO_DB?.trim()
  if (custom === 'off') return null
  const paths = platform === 'win32' ? path.win32 : path.posix
  const roots = [env.APPDATA, env.LOCALAPPDATA].filter(Boolean)
  // Compose also forwards .env, but a host path is not a container path.
  const candidates = platform === 'win32'
    ? (custom ? [custom] : roots.flatMap(root => ['ziyoumao/ziyoumao', 'ziyoumao'].map(dir => paths.join(root, dir, 'database.sqlite'))))
    : [containerDatabase, custom].filter(Boolean)
  return candidates.find(file => {
    if (!paths.isAbsolute(file) || paths.basename(file).toLowerCase() !== 'database.sqlite') return false
    try { return statSync(file).isFile() } catch { return false }
  }) ?? null
}
