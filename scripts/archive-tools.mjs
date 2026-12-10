import path from 'node:path'
import { fileURLToPath } from 'node:url'

export function portableArchiveCommand(stage, archive, platform = process.platform) {
  if (platform === 'win32') return {
    command: 'powershell.exe',
    args: ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', fileURLToPath(new URL('./create-windows-archive.ps1', import.meta.url)), '-Source', path.win32.toNamespacedPath(stage), '-Destination', path.win32.toNamespacedPath(archive)],
  }
  return { command: 'tar', args: ['-czf', archive, '-C', path.dirname(stage), path.basename(stage)] }
}

// Git Bash can put GNU tar ahead of Windows bsdtar on PATH. GNU tar treats
// drive letters as remote hosts and cannot create the ZIP archives we ship.
export function tarCommand(platform = process.platform, env = process.env) {
  if (platform !== 'win32') return 'tar'
  const systemRoot = env.SystemRoot || env.SYSTEMROOT || env.windir
  if (!systemRoot || !path.win32.isAbsolute(systemRoot)) throw new Error('无法定位 Windows 系统归档工具')
  return path.win32.join(systemRoot, 'System32', 'tar.exe')
}
