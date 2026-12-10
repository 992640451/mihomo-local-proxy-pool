param(
  [Parameter(Mandatory = $true)][string]$Source,
  [Parameter(Mandatory = $true)][string]$Destination
)
$ErrorActionPreference = 'Stop'
[System.AppContext]::SetSwitch('Switch.System.IO.UseLegacyPathHandling', $false)
[System.AppContext]::SetSwitch('Switch.System.IO.BlockLongPaths', $false)
Add-Type -AssemblyName System.IO.Compression.FileSystem
# ZipFile includes hidden files and keeps the single portable root directory.
# Recent Windows runner bsdtar builds can crash while creating large ZIPs.
[System.IO.Compression.ZipFile]::CreateFromDirectory(
  $Source,
  $Destination,
  [System.IO.Compression.CompressionLevel]::Optimal,
  $true
)
