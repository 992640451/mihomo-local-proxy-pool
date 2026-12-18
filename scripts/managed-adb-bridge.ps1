param([ValidateSet('start', 'stop', 'install', 'uninstall', 'watch')] [string] $Action = 'start')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$scriptPath = Join-Path $PSScriptRoot 'adb-bridge.mjs'
$arguments = '"' + $scriptPath + '" --managed-docker'
$logFile = Join-Path $root '.local\logs\adb-bridge.log'

function Write-BridgeLog([string] $Message) {
    # Never log the deployment, command output or exception text (may contain credentials).
    try {
        [IO.Directory]::CreateDirectory((Split-Path -Parent $logFile)) | Out-Null
        if ((Test-Path -LiteralPath $logFile) -and (Get-Item -LiteralPath $logFile).Length -gt 256KB) {
            Move-Item -LiteralPath $logFile -Destination "$logFile.1" -Force
        }
        Add-Content -LiteralPath $logFile -Encoding UTF8 -Value "$(Get-Date -Format o) pid=$PID $Message"
    } catch { Write-Warning 'Cannot write ADB bridge log.' }
}

trap {
    Write-BridgeLog "$Action failed: $($_.Exception.GetType().Name) at line $($_.InvocationInfo.ScriptLineNumber), HRESULT=$($_.Exception.HResult)"
    break
}

function Stop-ManagedBridge {
    # Leave manually started bridges and bridges from other checkouts alone.
    Get-CimInstance Win32_Process -Filter "Name='node.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine.TrimEnd().EndsWith($arguments) } |
        ForEach-Object {
            Write-BridgeLog "Stopping managed bridge pid=$($_.ProcessId)"
            Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue
        }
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
    $node = @(Get-Command node.exe -CommandType Application)[0].Source
    $bridge = Start-Process -FilePath $node -ArgumentList $arguments -WorkingDirectory $root -WindowStyle Hidden -PassThru
    for ($i = 0; $i -lt 100; $i++) {
        Start-Sleep -Milliseconds 100
        if (Test-BridgeListening) {
            Write-BridgeLog "Bridge listening pid=$($bridge.Id)"
            return
        }
        if ($bridge.HasExited) {
            Write-BridgeLog "Bridge startup failed pid=$($bridge.Id) exit=$($bridge.ExitCode)"
            break
        }
    }
    throw 'ADB bridge failed to start.'
}

function Test-ManagerReady($app) {
    # Select-Object -First aborts the upstream pipeline and logs event 4100 on PowerShell 5.1.
    $port = @($app.ports | Where-Object { $_.target -eq 4180 })[0]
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

if ($Action -eq 'watch') {
    # Login, the manager launcher and the recovery task may overlap.
    $created = $false
    $mutex = [Threading.Mutex]::new($true, 'Local\PPM-ADB-Bridge-45467', [ref]$created)
    if (-not $created) { exit 0 }
    Write-BridgeLog 'Watcher started'
    $misses = 0
    $lastFailure = $null
    try {
        while ($true) {
            try {
                $app = Get-BridgeDeployment
                if ($app -and (Test-ManagerReady $app)) {
                    if ($misses -ge 3) { Write-BridgeLog 'Manager ready again' }
                    $misses = 0
                    Start-ManagedBridge
                } elseif (++$misses -eq 3) {
                    # Stay idle when Docker is stopped. Allow short gaps during updates.
                    Write-BridgeLog 'Manager unavailable or bridge disabled, waiting'
                    Stop-ManagedBridge
                }
                if ($lastFailure) { Write-BridgeLog 'Watch check recovered' }
                $lastFailure = $null
            } catch {
                $failure = "$($_.Exception.GetType().Name) at line $($_.InvocationInfo.ScriptLineNumber)"
                if ($lastFailure -ne $failure) { Write-BridgeLog "Watch check failed: $failure" }
                $lastFailure = $failure
            }
            Start-Sleep -Seconds 5
        }
    } finally {
        Write-BridgeLog 'Watcher stopped'
        $mutex.Dispose()
    }
}

$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
$installed = $shortcut.TargetPath -eq $powerShell -and $shortcut.Arguments -eq $command

if ($Action -eq 'start') {
    $app = Get-BridgeDeployment
    if (-not $app) { exit 0 }
    if (-not $installed) {
        Start-ManagedBridge
        exit 0
    }
    # Launch through the desktop so closing an IDE or terminal cannot tear down the watcher.
    if (-not (Get-BridgeWatcher)) {
        Start-Process -FilePath "$env:SystemRoot\explorer.exe" -ArgumentList ('"' + $link + '"') -WindowStyle Hidden
    }
    if (Test-ManagerReady $app) {
        for ($i = 0; $i -lt 75; $i++) {
            if (Test-BridgeListening) { exit 0 }
            Start-Sleep -Milliseconds 200
        }
        throw 'ADB bridge did not start. Check .local\logs\adb-bridge.log.'
    }
    exit 0
}

# Even a LeastPrivilege task can run elevated for the built-in Administrator.
# The task only checks the mutex and asks Explorer to open the user's shortcut.
# Never run project files directly or load modules from the checkout in this task.
$check = @'
$lock = $null
if ([Threading.Mutex]::TryOpenExisting('Local\PPM-ADB-Bridge-45467', [ref]$lock)) { $lock.Dispose(); exit 0 }
$link = [IO.Path]::Combine([Environment]::GetFolderPath('Startup'), 'PPM-ADB-Bridge.lnk')
if ([IO.File]::Exists($link) -and [IO.File]::Exists('__WATCHER_SCRIPT__')) {
    [Diagnostics.Process]::Start([IO.Path]::Combine($env:SystemRoot, 'explorer.exe'), [char]34 + $link + [char]34) | Out-Null
}
'@
$check = $check.Replace('__WATCHER_SCRIPT__', $PSCommandPath.Replace("'", "''"))
$checkCommand = '-NoProfile -NonInteractive -WindowStyle Hidden -Command "' + ($check -replace '\r?\n', '; ') + '"'
$userSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$taskName = "PPM-ADB-Bridge-$userSid"
$task = Get-ScheduledTask -TaskPath '\' -TaskName $taskName -ErrorAction SilentlyContinue
if ($task -and ($task.Actions.Count -ne 1 -or $task.Actions[0].Execute -ne $powerShell -or
    $task.Actions[0].Arguments -ne $checkCommand)) {
    throw 'The scheduled task belongs to another installation.'
}

if ($Action -eq 'uninstall') {
    if ($task) { Unregister-ScheduledTask -InputObject $task -Confirm:$false }
    if ($installed) { Remove-Item -LiteralPath $link }
    Get-BridgeWatcher | ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
    Stop-ManagedBridge
    exit 0
}
if (-not (Get-BridgeDeployment)) { throw 'Configure the managed Docker ADB bridge first.' }
if (-not (Get-Command node.exe -CommandType Application)) { throw 'Node.js is required.' }
if ((Test-Path -LiteralPath $link) -and -not $installed) {
    if ($shortcut.WorkingDirectory -ne $root -or $shortcut.Arguments -notlike '*scripts/adb-bridge.mjs*') {
        throw 'The login shortcut belongs to another installation.'
    }
    $backup = Join-Path $root '.local\backups'
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    Copy-Item -LiteralPath $link -Destination (Join-Path $backup "PPM-ADB-Bridge-$(Get-Date -Format yyyyMMdd-HHmmss).lnk")
}

$actionSpec = New-ScheduledTaskAction -Execute $powerShell -Argument $checkCommand -WorkingDirectory "$env:SystemRoot\System32"
$timer = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1)
$timer.Repetition.StopAtDurationEnd = $false
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 1) `
    -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
$principal = New-ScheduledTaskPrincipal -UserId $userSid -LogonType Interactive -RunLevel Limited
$definition = New-ScheduledTask -Action $actionSpec -Trigger $timer -Settings $settings -Principal $principal `
    -Description 'Proxy Port Manager: restart the local Android bridge watcher if it has exited.'
$task = Register-ScheduledTask -TaskName $taskName -TaskPath '\' -InputObject $definition -Force:([bool]$task)
$shortcut.TargetPath = $powerShell
$shortcut.Arguments = $command
$shortcut.WorkingDirectory = $root
$shortcut.WindowStyle = 7
$shortcut.Save()

# Reinstall also moves any existing watcher out of the original launcher's process tree.
Get-BridgeWatcher | ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
Start-ScheduledTask -InputObject $task
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Milliseconds 300
    if (Get-BridgeWatcher) {
        Write-BridgeLog "Installed task $taskName"
        Write-Output "Installed $taskName"
        exit 0
    }
}
throw 'Scheduled watcher failed to start. Check the task and .local\logs\adb-bridge.log.'
