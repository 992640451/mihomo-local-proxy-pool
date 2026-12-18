param(
    [Parameter(Mandatory)][string]$Backup,
    [Parameter(Mandatory)][string]$ConfigFile,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$node = Join-Path $PSScriptRoot 'runtime\node.exe'
$script = Join-Path $PSScriptRoot 'app\migration.mjs'
$source = (Resolve-Path -LiteralPath $Backup).Path
$config = (Resolve-Path -LiteralPath $ConfigFile).Path
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $target) { throw 'Choose a new, unused destination.' }
$key = New-Object byte[] 32
$generator = [Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $generator.GetBytes($key)
    $protected = [Security.Cryptography.ProtectedData]::Protect($key, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    ([Convert]::ToBase64String($key) + ' ' + [Convert]::ToBase64String($protected)) | & $node $script $source $target $config
    if ($LASTEXITCODE -ne 0) { throw 'Staging failed.' }
} finally {
    [Array]::Clear($key, 0, $key.Length)
    $generator.Dispose()
}
