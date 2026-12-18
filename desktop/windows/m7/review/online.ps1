# Windows PowerShell 5.1. Test the shipped .NET assembly and a per-run isolated launcher.
param([string]$Version,[string]$Old='1.7.0',[switch]$Live)
$ErrorActionPreference='Stop'
$project=(Resolve-Path "$PSScriptRoot\..\..\..\..").Path
if(!$Version){$Version=(Get-Content "$project\package.json" -Raw|ConvertFrom-Json).version}
$dist="$project\.artifacts\windows-m7"
$assembly=[Reflection.Assembly]::LoadFrom("$dist\build\payload\ProxyPortManager.exe")
$type=$assembly.GetType('ProxyPortManager.DesktopUpdate',$true)
$instance=[Reflection.BindingFlags]'NonPublic,Instance'
$static=[Reflection.BindingFlags]'NonPublic,Static'
$none=[Threading.CancellationToken]::None
$id=[guid]::NewGuid().ToString('N')
$cache="$dist\online-$id"
$qa=Join-Path $env:LOCALAPPDATA "Proxy Port Manager M4\qa-m4\$id"
$data="$qa\Proxy Port Manager M4\desktop-m4"
$program="$qa\Programs\Proxy Port Manager"
$launcher="$program\ProxyPortManager.exe"
$package="$dist\ProxyPortManager-$Version.ppm"
$hash=(Get-FileHash $package).Hash.ToLowerInvariant()
function Assert-Update($Ok,$Label){if(!$Ok){throw $Label}}
function Assert-Invalid($Action){
    try {& $Action|Out-Null} catch {
        if($_.Exception.GetBaseException() -is [IO.InvalidDataException]){return}
        throw
    }
    throw 'Invalid input accepted'
}
function New-Release($Number,$Digest){
    $type.GetConstructors($instance)[0].Invoke(@($Number,'notes',$Digest))
}
function Invoke-Setup($Exe,$Options){
    $p=@{FilePath=$Exe;WindowStyle='Hidden';Wait=$true;PassThru=$true;RedirectStandardOutput="$cache\setup.log"}
    if($Options){$p.ArgumentList=$Options}
    $proc=Start-Process @p
    if($proc.ExitCode){throw (Get-Content "$cache\setup.log" -Encoding UTF8 -Raw)}
}
function Get-Slot($Expected){
    $slot=(Get-Content "$data\activation.json" -Raw|ConvertFrom-Json).Current
    $registry=Get-ItemProperty "HKCU:\Software\ProxyPortManagerQA\$id"
    Assert-Update ($slot.Version -eq $Expected -and $registry.DisplayVersion -eq $Expected) 'Installed version mismatch'
    Assert-Update ((Get-Content "$program\versions\$($slot.Id)\desktop-version.txt") -eq $Expected) 'Program version mismatch'
    return $slot.Id
}
Assert-Update ($assembly.GetName().Version.ToString(3) -eq $Version) 'Build the release first'
$prior=$env:PPM_SETUP_TEST_ID
$env:PPM_SETUP_TEST_ID=$id
New-Item -ItemType Directory -Path $cache|Out-Null
try {
    $release=New-Release $Version $hash
    $validate=$type.GetMethod('Validate',$instance)
    $stage=$type.GetMethod('Stage',$instance)
    $validate.Invoke($release,@($package))
    Assert-Invalid {$validate.Invoke((New-Release '9.9.9' $hash),@($package))}
    $assetHost=$type.GetMethod('IsAssetHost',$static)
    foreach($url in 'http://release-assets.githubusercontent.com/a','https://objects.githubusercontent.com.example.org/','https://localhost/'){
        Assert-Update (!$assetHost.Invoke($null,@([uri]$url))) 'Untrusted redirect'
    }
    $parse=$type.GetMethod('ParseLatest',$static)
    foreach($tag in 'https://example.org/tag/v1.7.1','https://github.com/992640451/mihomo-local-proxy-pool/releases/tag/v1.8.0-beta.1'){
        Assert-Invalid {$parse.Invoke($null,@($tag))}
    }
    $sums=$type.GetMethod('Checksum',$static)
    $line="$hash  ProxyPortManager-$Version.ppm"
    Assert-Update ($sums.Invoke($null,@($line,$Version)) -eq $hash) 'Checksum lookup failed'
    Assert-Invalid {$sums.Invoke($null,@(($line+[Environment]::NewLine+$line),$Version))}
    Assert-Invalid {$sums.Invoke($null,@($line,'9.9.9'))}
    $copy="$cache\ProxyPortManager-$Version.ppm"
    Copy-Item $package $copy
    Assert-Update ($stage.Invoke($release,@($cache,$none,$null,$false)) -eq $copy) 'Offline cache mismatch'
    $stream=[IO.File]::Open($copy,'Open','ReadWrite')
    try {
        $reader=New-Object IO.BinaryReader($stream)
        $null=$reader.ReadInt32()
        $len=$reader.ReadInt32()
        $stream.Position=8+$len+4
        $byte=$stream.ReadByte()
        $stream.Position--
        $stream.WriteByte($byte -bxor 1)
    } finally {$stream.Dispose()}
    $badHash=(Get-FileHash $copy).Hash.ToLowerInvariant()
    Assert-Invalid {$validate.Invoke((New-Release $Version $badHash),@($copy))}
    Assert-Invalid {$stage.Invoke($release,@($cache,$none,$null,$false))}
    Assert-Update (!(Test-Path $copy)) 'Invalid cache survived'
    Write-Output 'PASS target, redirects, version, checksums, cache and signature rejection'
    if($Live){
        $check=$type.GetMethod('Check',$static)
        $online=$check.Invoke($null,@('1.6.6',$none))
        $latest=$type.GetField('Version',$instance).GetValue($online)
        $newer=$check.Invoke($null,@('9.9.9',$none))
        Assert-Update ($null -eq $type.GetField('Digest',$instance).GetValue($newer)) 'Downgrade advertised'
        $cancel=[Threading.CancellationTokenSource]::new()
        $abort=[Action[int]]{param($percent) $cancel.Cancel()}
        try {$stage.Invoke($online,@($cache,$cancel.Token,$abort,$true))|Out-Null;throw 'Cancellation ignored'}
        catch {if(!$cancel.IsCancellationRequested){throw}}
        finally {$cancel.Dispose()}
        Assert-Update (!(Get-ChildItem $cache -Filter '*.part')) 'Incomplete download left behind'
        $script:lastPercent=-1
        $progress=[Action[int]]{param($percent) $script:lastPercent=$percent}
        $download=$stage.Invoke($online,@($cache,$none,$progress,$true))
        Assert-Update ($script:lastPercent -eq 100) 'Incomplete progress'
        $validate.Invoke($online,@($download))
        if($latest -eq $Version){
            Assert-Update ((Get-FileHash $download).Hash -eq $hash) 'Public file differs'
            $package=$download
        }
        Write-Output "PASS GitHub stable $latest, no downgrade, interrupted transfer, retry and signed download"
    }
    Invoke-Setup "$dist\ProxyPortManager-$Old-Setup.exe"
    $original=Get-Slot $Old
    Set-Content "$data\profiles\$original\sample.txt" 'retained'
    Invoke-Setup $launcher ('--update "'+$package+'"')
    $updated=Get-Slot $Version
    Assert-Update ((Get-Content "$data\profiles\$updated\sample.txt") -eq 'retained') 'Profile lost'
    Invoke-Setup $launcher '--rollback'
    $rollback=Get-Slot $Old
    Assert-Update ((Get-Content "$data\profiles\$rollback\sample.txt") -eq 'retained') 'Rollback data lost'
    Write-Output "PASS installed launcher $Old -> $Version -> $Old with retained profile"
} finally {
    try {
        if(Test-Path $launcher){Invoke-Setup $launcher '--uninstall'}
    } finally {$env:PPM_SETUP_TEST_ID=$prior}
}
