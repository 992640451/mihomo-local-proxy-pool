param(
    [Parameter(Mandatory)][string]$Backup,
    [Parameter(Mandatory)][string]$ConfigFile,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference='Stop'
$source=(Resolve-Path -LiteralPath $Backup).Path
$config=(Resolve-Path -LiteralPath $ConfigFile).Path
$target=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $target) { throw 'Destination already exists.' }
& "$PSScriptRoot\ProxyPortManager.exe" --stage $source $target $config | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Cannot stage cold backup. Check the offline data, key and account settings.' }
Write-Output $target
