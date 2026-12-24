param([Parameter(Mandatory=$true)][string]$Payload)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..\..\..").Path
$local="$root\.local\companion"
$go="$local\go\bin\go.exe"
if(!(Test-Path -LiteralPath $go)){ $go=(Get-Command go.exe).Source }
$dest=Join-Path $Payload 'runtime'
# Use the locally signed APKs without rebuilding or replacing Docker's live files.
foreach($file in 'ppm-lab.apk','ppm-path-check.apk'){
    $apk="$local\desktop\$file"
    if(!(Test-Path -LiteralPath $apk)){ $apk="$local\$file" }
    if(!(Test-Path -LiteralPath $apk)){throw "Missing $file. See companion/build.ps1."}
    Copy-Item -LiteralPath $apk -Destination $dest -Force
}
$original=$env:GOMODCACHE
Push-Location "$root\companion\gateway"
try {
    if(!$original -and (Test-Path "$local\modules")){ $env:GOMODCACHE="$local\modules" }
    & $go build -mod=readonly -buildvcs=false -trimpath -tags desktop -o "$dest\ppm-tun.exe" .
    if($LASTEXITCODE){ throw 'Desktop gateway build failed' }
    $modules=& $go list -mod=readonly -tags desktop -deps -f '{{if .Module}}{{.Module.Dir}}{{end}}' .
    if($LASTEXITCODE){throw 'Cannot enumerate gateway dependencies'}
    foreach($directory in ($modules | Where-Object { $_ -and $_ -ne $PWD.Path } | Sort-Object -Unique)){
        $name=Split-Path $directory -Leaf
        Copy-Item -LiteralPath "$directory\LICENSE" -Destination "$Payload\licenses\$name.txt" -Force
    }
    $sdk=& $go env GOROOT
    Copy-Item -LiteralPath "$sdk\LICENSE" -Destination "$Payload\licenses\go.txt" -Force
} finally {
    Pop-Location
    $env:GOMODCACHE=$original
}
$digests=@{}
foreach($file in 'ppm-lab.apk','ppm-path-check.apk','ppm-tun.exe'){
    $digests[$file]=(Get-FileHash -LiteralPath "$dest\$file" -Algorithm SHA256).Hash
}
$digests | ConvertTo-Json -Compress | Set-Content -Encoding Ascii -LiteralPath "$Payload\tun-hashes.json"
