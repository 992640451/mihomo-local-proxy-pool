param(
    [switch]$Native,
    [switch]$M5,
    [switch]$M6,
    [switch]$M7,
    [string]$Version,
    [string]$SigningKey,
    [switch]$PayloadOnly,
    [switch]$ReusePayload,
    [switch]$TestBuild
)
$ErrorActionPreference = 'Stop'
$parent = Split-Path -Parent $PSScriptRoot
$root = (Resolve-Path -LiteralPath (Join-Path $parent '..\..')).Path
$release = Join-Path $root '.artifacts\windows-m3'
if ($Native) { $release = Join-Path $root '.artifacts\windows-m4' }
if ($M7) {
    $M6=$true
    if (!$Version) { $Version=(Get-Content "$root\package.json" -Raw | ConvertFrom-Json).version }
    if ($ReusePayload) { throw 'A desktop release needs a full build for matching executable versions.' }
}
if ($M6) {
    $M5=$true
    if (!$Version) { $Version='1.8.0' }
}
if ($M5) {
    $Native=$true
    $release = Join-Path $root '.artifacts\windows-m5'
    if (!$Version) { $Version='1.7.0' }
}
if ($M6) { $release = Join-Path $root '.artifacts\windows-m6' }
if ($M7) { $release = Join-Path $root '.artifacts\windows-m7' }
if ($TestBuild) { $release = Join-Path $release 'test-build' }
$work = Join-Path $release 'build'
$payload = Join-Path $work 'payload'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!$Version) { $Version = (Get-Content "$root\package.json" -Raw | ConvertFrom-Json).version }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected x.y.z' }
if (!$SigningKey) {
    $SigningKey = Join-Path $env:LOCALAPPDATA 'Proxy Port Manager Build Keys\desktop-m3.dpapi'
    if ($TestBuild) { $SigningKey = Join-Path $work 'qa-only.dpapi' }
} elseif (!(Test-Path -LiteralPath $SigningKey)) { throw 'Signing key not found.' }
$publisher = Join-Path $work 'Publisher.key'
New-Item -ItemType Directory -Path $work -Force | Out-Null
$base = @('/nologo','/platform:x64','/optimize+','/codepage:65001','/warnaserror+',
    '/r:System.Web.Extensions.dll','/r:System.Security.dll','/r:System.IO.Compression.dll')
$versionSource = Join-Path $work 'AssemblyVersion.cs'
@"
[assembly: System.Reflection.AssemblyVersion("$Version.0")]
[assembly: System.Reflection.AssemblyFileVersion("$Version.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("$Version")]
"@ | Set-Content -LiteralPath $versionSource -Encoding Ascii
$common = @($versionSource,"$PSScriptRoot\Layout.cs","$PSScriptRoot\Package.cs")
if ($Native) { $base += '/define:M4' }
$packer = Join-Path $work 'Packer.exe'
& $compiler @base "/out:$packer" @common "$PSScriptRoot\Packer.cs"
if ($LASTEXITCODE) { throw 'Cannot build package tooling.' }
& $packer init $SigningKey $publisher
if ($LASTEXITCODE) { throw 'Cannot open publisher key.' }
if (!$ReusePayload) {
    if (Test-Path -LiteralPath $payload) {
        $resolved = (Resolve-Path -LiteralPath $payload).Path
        if ($resolved -ne $payload -or (Get-Item -LiteralPath $payload).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected build path.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
    if ($Native) { & "$parent\m4\compile.ps1" -Payload $payload -Publisher $publisher -VersionSource $versionSource -M5:$M5 -M6:$M6 -M7:$M7 }
    else { & "$parent\m1\build.ps1" -M3 -Payload $payload -Publisher $publisher }
    if ($LASTEXITCODE) { throw 'Application build failed.' }
    Copy-Item -LiteralPath $publisher -Destination "$work\Application.key"
} elseif ((Get-FileHash "$work\Application.key").Hash -ne (Get-FileHash $publisher).Hash) {
    throw 'Rebuild the application after a signing key change.'
}
Set-Content -LiteralPath "$payload\desktop-version.txt" -Value $Version -Encoding Ascii
if ($PayloadOnly) { return }
$icon = Join-Path $payload 'application.ico'
$launcher = Join-Path $work 'Launcher.exe'
$setup = Join-Path $release "ProxyPortManager-$Version-Setup.exe"
$package = Join-Path $release "ProxyPortManager-$Version.ppm"
$ui = @('/target:winexe','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:Microsoft.CSharp.dll',
    "/win32icon:$icon","/resource:$icon,Wizard.ico","/resource:$publisher,Publisher.key")
$common += @("$PSScriptRoot\Installer.cs","$PSScriptRoot\Deployment.cs","$PSScriptRoot\Wizard.cs")
& $compiler @base @ui "/out:$launcher" @common
if ($LASTEXITCODE) { throw 'Launcher build failed.' }
& $packer pack $SigningKey $payload $Version $package
if ($LASTEXITCODE) { throw 'Signing failed.' }
& $compiler @base @ui '/define:SETUP' "/resource:$launcher,Launcher.exe" "/resource:$package,Desktop.ppm" "/out:$setup" @common
if ($LASTEXITCODE) { throw 'Installer build failed.' }
foreach ($file in @($setup,$package)) {
    $digest = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$file.sha256" -Encoding Ascii -Value "$digest  $(Split-Path -Leaf $file)"
    Write-Output $file
}
if ($M7 -and !$TestBuild) {
    $publicOutput = Join-Path $root '.artifacts\windows'
    New-Item -ItemType Directory -Path $publicOutput -Force | Out-Null
    Copy-Item -LiteralPath $setup,"$setup.sha256",$package,"$package.sha256" -Destination $publicOutput -Force
}
