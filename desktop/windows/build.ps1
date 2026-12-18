param([string]$CorePath)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$output = Join-Path $root '.artifacts\windows-m0'
$runtime = Join-Path $output 'runtime'
$app = Join-Path $output 'app'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$node = (Get-Command node.exe -CommandType Application)[0].Source
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Install .NET Framework 4.8 on Windows x64.' }
if ((& $node -p "process.arch === 'x64' && Number(process.versions.node.split('.')[0]) >= 22") -ne 'true') {
    throw 'Build with Node.js 22+ x64.'
}
foreach ($directory in @($runtime, $app)) {
    New-Item -Path $directory -ItemType Directory -Force | Out-Null
}

# Hash of the extracted Windows x64 binary, not the release ZIP hash.
$coreHash = '84f8bcd390ee146cba87746fe5447eb1bfa534c8f03c52dd965ef207ae4f0eeb'
$target = Join-Path $runtime 'mihomo.exe'
if (-not $CorePath) {
    $CorePath = $target
    if (-not (Test-Path -LiteralPath $target)) {
        & $node (Join-Path $root 'scripts\fetch-mihomo.mjs') --output $target
        if ($LASTEXITCODE -ne 0) { throw 'Core download failed.' }
    }
}
if ((Get-FileHash -LiteralPath $CorePath -Algorithm SHA256).Hash -ne $coreHash) {
    throw 'Expected verified Mihomo 1.19.28 x64. Check the core manifest before upgrading.'
}
if ((Resolve-Path -LiteralPath $CorePath).Path -ne $target) { Copy-Item -LiteralPath $CorePath -Destination $target }
$embeddedNode = Join-Path $runtime 'node.exe'
if (-not (Test-Path -LiteralPath $embeddedNode) -or
    (Get-FileHash -LiteralPath $node).Hash -ne (Get-FileHash -LiteralPath $embeddedNode).Hash) {
    Copy-Item -LiteralPath $node -Destination $embeddedNode
}
Copy-Item -LiteralPath (Join-Path $root 'server\runtime\coreSupervisor.mjs') -Destination $app
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'worker.mjs') -Destination $app

$references = @('System.Xaml', 'System.Windows.Forms', 'System.Drawing', 'System.Web.Extensions',
    'WPF\PresentationCore', 'WPF\PresentationFramework', 'WPF\WindowsBase')
$refs = foreach ($assembly in $references) { '/r:' + (Join-Path $framework ($assembly + '.dll')) }
$exe = Join-Path $output 'ProxyPortManager.exe'
$icon = Join-Path $output 'application.ico'
& (Join-Path $PSScriptRoot 'icon.ps1') -OutputFile $icon
$sources = (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs').FullName
$xaml = Join-Path $PSScriptRoot 'MainWindow.xaml'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /warnaserror+ "/out:$exe" "/win32icon:$icon" "/resource:$xaml,MainWindow.xaml" @refs @sources
if ($LASTEXITCODE -ne 0) { throw 'Desktop compilation failed.' }
Write-Output $exe
