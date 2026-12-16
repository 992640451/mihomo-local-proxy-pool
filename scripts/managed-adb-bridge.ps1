param([ValidateSet('start', 'stop', 'install', 'uninstall', 'watch')] [string] $Action = 'start')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$scriptPath = Join-Path $PSScriptRoot 'adb-bridge.mjs'
$arguments = '"' + $scriptPath + '" --managed-docker'

function Stop-ManagedBridge {
    # Leave manually started bridges and bridges from other checkouts alone.
    Get-CimInstance Win32_Process -Filter "Name='node.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine.TrimEnd().EndsWith($arguments) } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
}

if ($Action -eq 'stop') { Stop-ManagedBridge; exit 0 }

$compose = Join-Path $root '.local\updater\control\deployment.compose.json'
function Get-BridgeDeployment {
    if (-not (Test-Path -LiteralPath $compose)) { return }
    $config = Get-Content -LiteralPath $compose -Raw -Encoding UTF8 | ConvertFrom-Json
    $app = $config.services.'proxy-port-manager'
    if ($app.environment.PPM_ADB_BRIDGE_TOKEN) { return $app }
}

function Test-BridgeListening {
    $listeners = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
    return $null -ne ($listeners | Where-Object { $_.Port -eq 45467 -and $_.Address.ToString() -eq '127.0.0.1' })
}

function Start-ManagedBridge {
    if (Test-BridgeListening) { return }
    $node = (Get-Command node.exe -CommandType Application | Select-Object -First 1).Source
    $bridge = Start-Process -FilePath $node -ArgumentList $arguments -WorkingDirectory $root -WindowStyle Hidden -PassThru
    for ($i = 0; $i -lt 100; $i++) {
        Start-Sleep -Milliseconds 100
        if (Test-BridgeListening) { return }
        if ($bridge.HasExited) { break }
    }
    throw 'ADB bridge failed to start.'
}

function Test-ManagerReady($app) {
    $port = $app.ports | Where-Object { $_.target -eq 4180 } | Select-Object -First 1
    if (-not $port.published) { return $false }
    $request = [Net.HttpWebRequest]::Create("http://127.0.0.1:$([int]$port.published)/healthz")
    $request.Proxy = $null
    $request.AllowAutoRedirect = $false
    $request.Timeout = 1500
    try {
        $response = $request.GetResponse()
        try { return $response.StatusCode -eq 200 }
        finally { $response.Dispose() }
    } catch { return $false }
}

$startup = [Environment]::GetFolderPath('Startup')
$link = Join-Path $startup 'PPM-ADB-Bridge.lnk'
$powerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$command = '-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + $PSCommandPath + '" watch'

function Get-BridgeWatcher {
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine.TrimEnd().EndsWith($command) }
}

function Start-BridgeWatcher {
    if (-not (Get-BridgeWatcher)) {
        Start-Process -FilePath $powerShell -ArgumentList $command -WorkingDirectory $root -WindowStyle Hidden
    }
}

if ($Action -eq 'watch') {
    # The login shortcut and the manager launcher may run at the same time.
    $created = $false
    $mutex = [Threading.Mutex]::new($true, 'Local\PPM-ADB-Bridge-45467', [ref]$created)
    if (-not $created) { exit 0 }
    # Stay idle when Docker is stopped. Allow short gaps during container updates.
    $misses = 0
    while ($true) {
        try {
            $app = Get-BridgeDeployment
            if ($app -and (Test-ManagerReady $app)) {
                $misses = 0
                Start-ManagedBridge
            } elseif (++$misses -eq 3) {
                Stop-ManagedBridge
            }
        } catch { Write-Warning $_.Exception.Message }
        Start-Sleep -Seconds 5
    }
}

if ($Action -eq 'start') {
    if (Get-BridgeDeployment) {
        Start-ManagedBridge
        if ((Test-Path -LiteralPath $link) -and (New-Object -ComObject WScript.Shell).CreateShortcut($link).Arguments -eq $command) {
            Start-BridgeWatcher
        }
    }
    exit 0
}

$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
if ($Action -eq 'uninstall') {
    if ($shortcut.Arguments -eq $command) { Remove-Item -LiteralPath $link }
    Get-BridgeWatcher | ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
    Stop-ManagedBridge
    exit 0
}
if (-not (Get-BridgeDeployment)) { throw 'Configure the managed Docker ADB bridge first.' }
if (-not (Get-Command node.exe -CommandType Application)) { throw 'Node.js is required.' }
if ((Test-Path -LiteralPath $link) -and $shortcut.Arguments -ne $command) {
    if ($shortcut.WorkingDirectory -ne $root -or $shortcut.Arguments -notlike '*scripts/adb-bridge.mjs*') {
        throw 'The login shortcut belongs to another installation.'
    }
    $backup = Join-Path $root '.local\backups'
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    Copy-Item -LiteralPath $link -Destination (Join-Path $backup "PPM-ADB-Bridge-$(Get-Date -Format yyyyMMdd-HHmmss).lnk")
}
$shortcut.TargetPath = $powerShell
$shortcut.Arguments = $command
$shortcut.WorkingDirectory = $root
$shortcut.WindowStyle = 7
$shortcut.Save()
Start-BridgeWatcher
Write-Output "Installed $link"
