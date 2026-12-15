param([ValidateSet('start', 'stop')] [string] $Action = 'start')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$scriptPath = Join-Path $PSScriptRoot 'adb-bridge.mjs'
$arguments = '"' + $scriptPath + '" --managed-docker'

if ($Action -eq 'stop') {
    # Leave manually started bridges and bridges from other checkouts alone.
    Get-CimInstance Win32_Process -Filter "Name='node.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine.TrimEnd().EndsWith($arguments) } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
    exit 0
}

$compose = Join-Path $root '.local\updater\control\deployment.compose.json'
if (-not (Test-Path -LiteralPath $compose)) { exit 0 }
$config = Get-Content -LiteralPath $compose -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $config.services.'proxy-port-manager'.environment.PPM_ADB_BRIDGE_TOKEN) { exit 0 }

function Test-BridgeListening {
    $listeners = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
    return $null -ne ($listeners | Where-Object { $_.Port -eq 45467 -and $_.Address.ToString() -eq '127.0.0.1' })
}

if (Test-BridgeListening) { exit 0 }
$node = (Get-Command node.exe -CommandType Application | Select-Object -First 1).Source
$bridge = Start-Process -FilePath $node -ArgumentList $arguments -WorkingDirectory $root -WindowStyle Hidden -PassThru
for ($i = 0; $i -lt 100; $i++) {
    Start-Sleep -Milliseconds 100
    if (Test-BridgeListening) { exit 0 }
    if ($bridge.HasExited) { break }
}
exit 1
