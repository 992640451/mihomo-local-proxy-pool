import { createHash } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { win32 as path } from 'node:path'

export const deviceHash = value => createHash('sha256').update(value).digest('hex').slice(0, 24)
export const localSerial = serial => /^(?:127\.0\.0\.1:|emulator-)\d{4,5}$/.test(serial)

// Query the host once. Only the Windows bridge reads installation paths and
// listener ownership. Never send host paths or raw Android IDs to the UI.
const inventory = String.raw`
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$blue = Get-ItemProperty 'HKLM:\SOFTWARE\BlueStacks_nxt' -ErrorAction SilentlyContinue
$geny = foreach ($base in 'SOFTWARE','SOFTWARE\WOW6432Node') {
  $key = Get-ItemProperty "HKLM:\$base\Microsoft\Windows\CurrentVersion\Uninstall\{6D180286-D4DF-40EF-9227-923B9C07C08A}_is1" -ErrorAction SilentlyContinue
  if ($key.Publisher -ceq 'Genymobile') { $key.InstallLocation; break }
}
$owners = @{}
Get-Process -Name HD-Player,qemu-system-x86_64,MuMuNxDevice,MuMuPlayer -ErrorAction SilentlyContinue | ForEach-Object {
  $owners[$_.Id] = $_.Path
}
$ports = if ($owners.Count) {
  Get-NetTCPConnection -State Listen -LocalAddress 127.0.0.1 -ErrorAction SilentlyContinue | ForEach-Object {
    $file = $owners[[int]$_.OwningProcess]
    if ($file) { @{ port=$_.LocalPort; file=$file } }
  }
}
@{ geny=$geny; blue=$blue.InstallDir; data=$blue.UserDefinedDir; ports=@($ports) } | ConvertTo-Json -Compress
`

function endpoint(port) {
  return Number.isInteger(port) && port >= 1024 && port <= 65535 ? '127.0.0.1:' + port : null
}

export function genymotion(result, owns) {
  if (result.exit_code !== 0 || !Array.isArray(result.instances)) throw Error('Invalid gmtool result')
  const devices = []
  for (const row of result.instances) {
    if (!/^[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}$/i.test(row?.uuid) || !/[1-9a-f]/i.test(row.uuid)) continue
    const id = deviceHash('genymotion:' + row.uuid.toLowerCase())
    const serial = endpoint(row.adb_serial_port)
    const local = serial && serial === row.adb_serial
    devices.push({ id, name: row.name || 'Genymotion', provider: 'Genymotion', serial: local && row.state === 'on' ? serial : null,
      state: row.state !== 'on' ? 'offline' : local && owns(row.adb_serial_port) ? 'waiting' : 'unverified' })
  }
  return devices
}

export function blueStacks(config, owns) {
  const instances = new Map()
  const enabled = /^bst\.enable_adb_access="1"$/m.test(config)
  for (const line of config.split(/\r?\n/)) {
    const match = /^bst\.instance\.([\w-]+)\.(display_name|android_id|adb_port|status\.adb_port)="([^"]*)"$/.exec(line)
    if (!match) continue
    const [, key, field, value] = match
    if (!instances.has(key)) instances.set(key, {})
    const instance = instances.get(key)
    if (field in instance) throw Error('Duplicate BlueStacks field')
    instance[field] = value
  }
  const devices = []
  for (const [key, row] of instances) {
    if (!/^[a-f\d]{8,32}$/i.test(row.android_id)) continue
    const port = Number(row['status.adb_port'] ?? row.adb_port)
    const serial = endpoint(port)
    devices.push({ id: deviceHash('android:' + row.android_id.toLowerCase()), name: row.display_name || key,
      provider: 'BlueStacks 5', serial, state: !enabled ? 'adbDisabled' : !serial ? 'unverified' : owns(port) ? 'waiting' : 'offline' })
  }
  return devices
}

export function rejectConflicts(devices) {
  const ids = new Set(), duplicates = new Set()
  for (const item of devices) {
    if (ids.has(item.id)) duplicates.add(item.id)
    ids.add(item.id)
  }
  for (const [index, item] of devices.entries()) {
    if (duplicates.has(item.id)) {
      item.id = 'duplicate:' + index
      item.state = 'ambiguous'
    }
    if (item.serial && devices.some(other => other !== item && other.serial === item.serial)) item.state = 'ambiguous'
  }
  return devices
}

export async function windowsEmulators(run) {
  const host = JSON.parse(await run('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', inventory]))
  const local = dir => /^[a-z]:\\/i.test(dir)
  const owns = file => port => host.ports.some(entry => entry.port === port && entry.file.toLowerCase() === file.toLowerCase())
  const devices = [], candidates = [], warnings = []
  if (local(host.geny)) {
    candidates.push(path.join(host.geny, 'tools', 'adb.exe'))
    try {
      const output = await run(path.join(host.geny, 'gmtool.exe'), ['--format', 'compactjson', 'admin', 'list'], 4000)
      devices.push(...genymotion(JSON.parse(output), owns(path.join(host.geny, 'qemu', 'x86_64', 'qemu-system-x86_64.exe'))))
    } catch { warnings.push('无法读取 Genymotion 实例，请检查 gmtool admin list。') }
  }
  if (local(host.blue) && local(host.data)) {
    candidates.push(path.join(host.blue, 'HD-Adb.exe'))
    try {
      const config = await readFile(path.join(host.data, 'bluestacks.conf'), 'utf8')
      devices.push(...blueStacks(config, owns(path.join(host.blue, 'HD-Player.exe'))))
    } catch { warnings.push('无法读取 BlueStacks 5 实例，请检查安装目录和配置。') }
  }
  const mumu = host.ports.filter(item => /^(MuMuNxDevice|MuMuPlayer)\.exe$/i.test(path.basename(item.file))).map(item => endpoint(item.port))
  return { devices: rejectConflicts(devices), candidates, mumu, warnings }
}
