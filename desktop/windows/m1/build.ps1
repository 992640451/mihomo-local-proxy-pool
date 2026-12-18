param([string]$CorePath, [switch]$M2, [switch]$M3, [string]$Payload, [string]$Publisher)
$ErrorActionPreference = 'Stop'
$parent = Split-Path -Parent $PSScriptRoot
$root = (Resolve-Path -LiteralPath (Join-Path $parent '..\..')).Path
$out = Join-Path $root '.artifacts\windows-m1'
if ($M2) { $out = Join-Path $root '.artifacts\windows-m2' }
if ($M3) { $M2 = $true; $out = $Payload }
$runtime = Join-Path $out 'runtime'
$app = Join-Path $out 'app'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$node = (Get-Command node.exe -CommandType Application)[0].Source
if ((& $node -p "process.arch === 'x64' && Number(process.versions.node.split('.')[0]) >= 22") -ne 'true') {
    throw 'Build with Node.js 22+ x64.'
}
foreach ($directory in @($runtime, $app, "$app\node_modules")) {
    New-Item -Path $directory -ItemType Directory -Force | Out-Null
}
$target = Join-Path $runtime 'mihomo.exe'
if (-not $CorePath) {
    $CorePath = @($target, "$root\.artifacts\windows-m1\runtime\mihomo.exe", "$root\.artifacts\windows-m0\runtime\mihomo.exe") | Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
    if (-not $CorePath) {
        & $node (Join-Path $root 'scripts\fetch-mihomo.mjs') --output $target
        if ($LASTEXITCODE -ne 0) { throw 'Core download failed.' }
        $CorePath = $target
    }
}
if ((Get-FileHash -LiteralPath $CorePath).Hash -ne '84f8bcd390ee146cba87746fe5447eb1bfa534c8f03c52dd965ef207ae4f0eeb') {
    throw 'Expected verified Mihomo 1.19.28 x64.'
}
if (-not (Test-Path -LiteralPath $target) -or (Get-FileHash $target).Hash -ne (Get-FileHash $CorePath).Hash) {
    Copy-Item -LiteralPath $CorePath -Destination $target
}
if (-not (Test-Path "$runtime\node.exe") -or (Get-FileHash $node).Hash -ne (Get-FileHash "$runtime\node.exe").Hash) {
    Copy-Item -LiteralPath $node -Destination "$runtime\node.exe"
}
# Copy only code, never an environment file or deployment profile.
foreach ($module in @('server', 'shared', 'node_modules\undici', 'node_modules\yaml')) {
    Copy-Item -LiteralPath (Join-Path $root $module) -Destination (Split-Path -Parent (Join-Path $app $module)) -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $root 'package.json') -Destination $app
foreach ($module in @('worker.mjs','devices.mjs','manager.mjs')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $module) -Destination $app
}
if ($M2) {
    $extra = Join-Path $parent 'm2'
    Copy-Item -LiteralPath "$PSScriptRoot\manager.mjs" -Destination "$app\base.mjs"
    Copy-Item -Path "$extra\*.mjs" -Exclude 'verify*.mjs','dependencies.mjs' -Destination $app
    New-Item -ItemType Directory -Path "$app\release" -Force | Out-Null
    Copy-Item -LiteralPath "$root\release\update-public-keys.json" -Destination "$app\release"
    Copy-Item -LiteralPath "$extra\stage.ps1" -Destination $out
    Copy-Item -LiteralPath "$extra\ppm.cmd" -Destination $out
    New-Item -ItemType Directory -Path "$app\scripts" -Force | Out-Null
    Copy-Item -LiteralPath "$root\scripts\automation-cli.mjs","$root\scripts\session-launcher.mjs" -Destination "$app\scripts"
    & $node "$extra\dependencies.mjs" $root $app
    if ($LASTEXITCODE -ne 0) { throw 'Dependency copy failed.' }
}
& $node --input-type=module -e "import {pathToFileURL} from 'node:url'; await import(pathToFileURL(process.argv[1]))" "$app\manager.mjs"
if ($LASTEXITCODE -ne 0) { throw 'Worker dependency check failed.' }
$icon = Join-Path $out 'application.ico'
& (Join-Path $parent 'icon.ps1') -OutputFile $icon
$refs = foreach ($assembly in @('System.Xaml','System.Windows.Forms','System.Drawing','System.Web.Extensions','System.Security',
    'WPF\PresentationCore','WPF\PresentationFramework','WPF\WindowsBase')) {
    '/r:' + (Join-Path $framework ($assembly + '.dll'))
}
$exe = Join-Path $out 'ProxyPortManager.exe'
$sources = (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs').FullName
$layout = Join-Path $PSScriptRoot 'Window.xaml'
if ($M2) {
    $sources = @($sources) + @(Get-ChildItem -LiteralPath $extra -Filter '*.cs' | ForEach-Object { $_.FullName })
    $refs += '/define:M2'
}
if ($M3) {
    $sources += @("$parent\m3\Application.cs","$parent\m3\Layout.cs","$parent\m3\Package.cs")
    $refs += @('/define:M3','/r:System.IO.Compression.dll',"/resource:$Publisher,Publisher.key")
    Copy-Item -LiteralPath "$root\LICENSE" -Destination $out
}
& "$framework\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /warnaserror+ "/out:$exe" "/win32icon:$icon" "/resource:$layout,Window.xaml" @refs "$parent\WorkerJob.cs" @sources
if ($LASTEXITCODE -ne 0) { throw 'Desktop compilation failed.' }
Write-Output $exe
