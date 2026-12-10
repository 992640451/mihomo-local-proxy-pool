param(
  [Parameter(Mandatory = $true)][string]$Archive,
  [Parameter(Mandatory = $true)][string]$Destination
)
$ErrorActionPreference = 'Stop'
[System.AppContext]::SetSwitch('Switch.System.IO.UseLegacyPathHandling', $false)
[System.AppContext]::SetSwitch('Switch.System.IO.BlockLongPaths', $false)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$destinationRoot = [System.IO.Path]::GetFullPath($Destination).TrimEnd('\') + '\'
$zip = [System.IO.Compression.ZipFile]::OpenRead($Archive)
try {
  if ($zip.Entries.Count -gt 100000) { throw 'Archive has too many entries' }
  $names = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
  foreach ($entry in $zip.Entries) {
    $name = $entry.FullName.Replace('\', '/')
    if (-not $name -or $name -match '^/|:|[\x00-\x1f]' -or ($name.Split('/') -contains '..')) { throw 'Unsafe archive path' }
    # Prevent Windows aliases, alternate streams and file/directory collisions.
    foreach ($segment in $name.TrimEnd('/').Split('/')) {
      if (-not $segment -or $segment.EndsWith('.') -or $segment.EndsWith(' ') -or $segment -match '^(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)') { throw 'Unsafe Windows archive name' }
    }
    $target = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($destinationRoot, $name.Replace('/', '\')))
    if (-not $target.StartsWith($destinationRoot, [System.StringComparison]::OrdinalIgnoreCase)) { throw 'Archive escapes destination' }
    if (-not $names.Add($target.TrimEnd('\'))) { throw 'Duplicate archive entry' }
    $kind = ($entry.ExternalAttributes -shr 16) -band 0xF000
    if (($kind -ne 0 -and $kind -ne 0x8000 -and $kind -ne 0x4000) -or ($entry.ExternalAttributes -band 0x400)) { throw 'Archive links and special files are unsupported' }
  }
} finally { $zip.Dispose() }
# Extract only after every entry has passed validation. Existing files are never
# overwritten, and .NET performs its own containment checks during extraction.
[System.IO.Compression.ZipFile]::ExtractToDirectory($Archive, $Destination)
