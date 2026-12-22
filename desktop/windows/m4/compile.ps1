param([string]$Payload,[string]$Publisher,[string]$VersionSource,[switch]$Checks,[switch]$M5,[switch]$M6,[switch]$M7,[switch]$Review)
$ErrorActionPreference='Stop'
$parent=Split-Path -Parent $PSScriptRoot
$root=(Resolve-Path "$parent\..\..").Path
$deps="$root\.artifacts\windows-m4\deps"
New-Item -ItemType Directory -Force -Path $deps,"$Payload\runtime","$Payload\licenses" | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Copy-PackageAssembly($package,$version,$framework,$digest) {
    $id=$package.ToLowerInvariant()
    $file="$deps\$id.$version.nupkg"
    if (!(Test-Path -LiteralPath $file)) {
        Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/$id/$version/$id.$version.nupkg" -OutFile $file
    }
    if ((Get-FileHash -LiteralPath $file).Hash -ne $digest) { throw "Digest mismatch: $id" }
    $zip=[IO.Compression.ZipFile]::OpenRead($file)
    try {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("lib/$framework/$package.dll"),"$Payload\$package.dll",$true)
        if ($zip.GetEntry('LICENSE.md')) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('LICENSE.md'),"$Payload\licenses\$package.md",$true)
        } elseif ($package -eq 'YamlDotNet') {
            $mit=Get-Content -LiteralPath "$root\LICENSE" -Raw
            $mit -replace '(?m)^Copyright[^\r\n]+','Copyright (c) Antoine Aubry and contributors' | Set-Content -LiteralPath "$Payload\licenses\YamlDotNet.md" -Encoding UTF8
        }
    } finally { $zip.Dispose() }
}
Copy-PackageAssembly 'YamlDotNet' 16.3.0 net47 E068BCC1243C46C8BFDFE2F27A026BFFF03CDE7C67D9F37C2CDD70BD24A9DFD4
Copy-PackageAssembly 'Newtonsoft.Json' 13.0.3 net45 872FC189E638AB1056555B03AAA38F68BCB54286E221AA646EB1129BABF63C77
Copy-PackageAssembly 'BouncyCastle.Cryptography' 2.6.2 net461 623936FB1FD171579C706390390711282898CF2C759A5167852E5AB82208F8CB
$core=@('windows-m3\build\payload','windows-m2','windows-m1','windows-m0') | ForEach-Object { "$root\.artifacts\$_\runtime\mihomo.exe" } | Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
if (!$core) {
    $core="$deps\mihomo.exe"
    & node "$root\scripts\fetch-mihomo.mjs" --output $core
}
if ((Get-FileHash -LiteralPath $core).Hash -ne '84f8bcd390ee146cba87746fe5447eb1bfa534c8f03c52dd965ef207ae4f0eeb') {throw 'Unexpected core'}
Copy-Item -LiteralPath $core -Destination "$Payload\runtime\mihomo.exe" -Force
Copy-Item -LiteralPath "$root\LICENSE" -Destination $Payload -Force
Copy-Item -LiteralPath "$PSScriptRoot\stage.ps1" -Destination $Payload -Force
& "$parent\icon.ps1" -OutputFile "$Payload\application.ico"
$framework="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& node "$PSScriptRoot\resources.mjs" $deps
if ($LASTEXITCODE) {throw 'Protocol generation failed'}
$refs=foreach($a in @('System.Xaml','System.Windows.Forms','System.Drawing','System.Web.Extensions','System.Security','System.IO.Compression',
    'WPF\PresentationCore','WPF\PresentationFramework','WPF\WindowsBase')) { "/r:$framework\$a.dll" }
$sources=@("$parent\WorkerJob.cs","$parent\m3\Application.cs","$parent\m3\Layout.cs","$parent\m3\Package.cs")
$sources+=@(Get-ChildItem "$parent\m1\*.cs","$parent\m2\*.cs","$PSScriptRoot\*.cs" -Exclude Cli.cs | ForEach-Object { $_.FullName })
if ($VersionSource) { $sources+=$VersionSource }
$flags=@('/nologo','/platform:x64','/optimize+','/codepage:65001','/warnaserror+','/define:M2;M3;M4',"/r:$Payload\Newtonsoft.Json.dll")
$refs+=@("/resource:$deps\openapi.json,openapi.json","/resource:$deps\capture.txt,capture.txt")
$window="$parent\m1\Window.xaml"
if ($M7) {
    $window="$parent\m7\Window.xaml"
    $icons="$root\.artifacts\windows-m7-ui"
    $tools="$icons\tools"
    if(!(Test-Path -LiteralPath "$tools\node_modules\@resvg\resvg-js\package.json")){
        & npm.cmd install --prefix $tools --ignore-scripts --no-audit --no-fund --save-exact '@resvg/resvg-js@2.6.2'
        if($LASTEXITCODE){throw 'Cannot prepare SVG converter'}
    }
    & node "$parent\m7\assets.mjs" $tools "$icons\wpf.json" $root
    if($LASTEXITCODE){throw 'Cannot generate WPF resources'}
    $refs+="/resource:$icons\wpf.json,wpf.json"
    Copy-Item "$root\src\assets\round-flags\LICENSE.md" "$Payload\licenses\CircleFlags.md"
    Copy-Item "$root\node_modules\@phosphor-icons\react\LICENSE" "$Payload\licenses\Phosphor.txt"
    $M6=$true
    $flags+='/define:M7'
    $sources+="$parent\m3\Deployment.cs"
    $sources+=@(Get-ChildItem "$parent\m7\*.cs" | ForEach-Object { $_.FullName })
    $refs+='/r:Microsoft.CSharp.dll'
}
if ($M6) {
    $M5=$true
    $flags+='/define:M6'
    & node "$parent\m6\regions.mjs" "$deps\regions.json"
    if($LASTEXITCODE){throw 'Region generation failed'}
    $refs+="/resource:$deps\regions.json,regions.json"
    $sources+=@(Get-ChildItem "$parent\m6\*.cs" | ForEach-Object { $_.FullName })
}
if ($M5) {
    & "$parent\m5\package.ps1" -Payload $Payload
    $refs+="/resource:$Payload\tun-hashes.json,tun-hashes.json"
    $flags+='/define:M5'
    $sources+=@(Get-ChildItem "$parent\m5\*.cs" | ForEach-Object { $_.FullName })
    if($Checks){ $sources+=@(Get-ChildItem "$parent\m5\tests\*.cs" | ForEach-Object { $_.FullName }) }
}
if ($Review) {
    if (!$M7) { throw 'The visual review requires M7.' }
    $flags+='/define:M7_REVIEW'
    $reviewDir="$icons\review"
    New-Item -ItemType Directory -Path $reviewDir -Force | Out-Null
    Copy-Item -Path "$Payload\*.dll" -Destination $reviewDir -Force
    & "$framework\csc.exe" @flags /target:exe /main:ProxyPortManager.ReviewRunner "/out:$reviewDir\Review.exe" "/resource:$window,Window.xaml" "/resource:$PSScriptRoot\schema.json,schema.json" "/resource:$PSScriptRoot\entry.txt,entry.txt" "/r:$Payload\YamlDotNet.dll" "/r:$Payload\BouncyCastle.Cryptography.dll" @refs @sources "$parent\m7\review\Review.cs"
    if ($LASTEXITCODE) {throw 'Cannot build visual review'}
    & "$reviewDir\Review.exe"
    if ($LASTEXITCODE) {throw 'Visual review failed'}
    return
}
if($Checks){
    $checksPath=Join-Path $deps 'checks'
    if($M5){$checksPath=Join-Path $root '.artifacts\windows-m5\checks'}
    New-Item -ItemType Directory -Path $checksPath -Force | Out-Null
    Copy-Item -Path "$Payload\*.dll" -Destination $checksPath -Force
    & "$framework\csc.exe" @flags /target:exe /main:ProxyPortManager.NativeChecks "/out:$checksPath\Checks.exe" "/resource:$PSScriptRoot\schema.json,schema.json" "/resource:$PSScriptRoot\entry.txt,entry.txt" "/r:$Payload\YamlDotNet.dll" "/r:$Payload\BouncyCastle.Cryptography.dll" @refs @sources "$PSScriptRoot\tests\Checks.cs"
    if ($LASTEXITCODE) {throw 'Cannot build checks'}
    & "$checksPath\Checks.exe" $Payload
    if ($LASTEXITCODE) {throw 'Native checks failed'}
    return
}
& "$framework\csc.exe" @flags /target:winexe "/out:$Payload\ProxyPortManager.exe" "/win32icon:$Payload\application.ico" "/resource:$window,Window.xaml" "/resource:$Publisher,Publisher.key" "/resource:$PSScriptRoot\schema.json,schema.json" "/resource:$PSScriptRoot\entry.txt,entry.txt" "/r:$Payload\YamlDotNet.dll" "/r:$Payload\BouncyCastle.Cryptography.dll" @refs @sources
if($LASTEXITCODE){throw 'Native desktop compilation failed'}
& "$framework\csc.exe" @flags "/out:$Payload\ppm.exe" "$PSScriptRoot\Cli.cs" @($VersionSource | Where-Object { $_ })
if($LASTEXITCODE){throw 'Native CLI compilation failed'}
