import { cpSync, readFileSync, existsSync, writeFileSync } from 'node:fs'
import { createHash } from 'node:crypto'
import path from 'node:path'

const [, , root, app] = process.argv
const lock = JSON.parse(readFileSync(path.join(root, 'package-lock.json'), 'utf8'))
const marker = path.join(app, '.dependencies')
const version = createHash('sha256').update(JSON.stringify(lock.packages)).digest('hex')
if (existsSync(marker) && readFileSync(marker,'utf8') === version) process.exit(0)
// Retain the lockfile's nested dependency layout, excluding the web frontend.
for (const [name, entry] of Object.entries(lock.packages)) {
  if (!name.startsWith('node_modules/') || entry.dev || entry.optional ||
      /^node_modules\/(@phosphor-icons|react|react-dom|scheduler|undici|yaml)(\/|$)/.test(name)) continue
  if (name.includes('..') || entry.link) throw new Error('Unexpected package path')
  cpSync(path.join(root, name), path.join(app, name), { recursive: true })
}
writeFileSync(marker,version)
