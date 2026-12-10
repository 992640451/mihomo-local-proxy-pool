import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { run } from './process.mjs'

export async function extractWindowsZip(archive, destination) {
  const script = fileURLToPath(new URL('./windowsZip.ps1', import.meta.url))
  await run('powershell.exe', ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', script, '-Archive', path.resolve(archive), '-Destination', path.resolve(destination)], { timeout: 15 * 60 * 1000 })
}
