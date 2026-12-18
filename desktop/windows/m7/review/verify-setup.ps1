param([string]$Version,[string]$Old='1.6.7')
$ErrorActionPreference='Stop'
$project=(Resolve-Path "$PSScriptRoot\..\..\..\..").Path
if (!$Version) { $Version=(Get-Content "$project\package.json" -Raw | ConvertFrom-Json).version }
$baseline=Join-Path $project '.artifacts\windows-m4'
$release=(Resolve-Path "$PSScriptRoot\..\..\..\..\.artifacts\windows-m7").Path
$id=[guid]::NewGuid().ToString('N')
$product='Proxy Port Manager M4'
$homeDir=Join-Path $env:LOCALAPPDATA "$product\qa-m4\$id"
$legacyProgram=Join-Path $homeDir "Programs\$product"
$program=Join-Path $homeDir 'Programs\Proxy Port Manager'
$secondDrive=Join-Path $release "wizard-review\$id"
$custom=Join-Path $secondDrive ("Pool test "+[char]0x4ee3+[char]0x7406)
$data=Join-Path $homeDir "$product\desktop-m4"
$registry="HKCU:\Software\ProxyPortManagerQA\$id"
$setup=Join-Path $release "ProxyPortManager-$Version-Setup.exe"
$previous=@{}
foreach($name in 'PPM_SETUP_TEST_ID','PPM_SETUP_TEST_DRIVE_ROOT','PPM_SETUP_TEST_DESKTOP','PPM_SETUP_TEST_DESTINATION'){
    $previous[$name]=[Environment]::GetEnvironmentVariable($name)
}
function Read-Activation {
    Get-Content -LiteralPath "$data\activation.json" -Raw -Encoding UTF8 | ConvertFrom-Json
}
function Assert-Setup([bool]$Ok,[string]$Message) {
    if(!$Ok){throw $Message}
}
function Invoke-Package([string]$Exe,[string]$Options='',[string]$ExpectedFailure='') {
    $log=Join-Path $homeDir 'result.log'
    $parameters=@{FilePath=$Exe;WindowStyle='Hidden';Wait=$true;PassThru=$true;RedirectStandardOutput=$log;WorkingDirectory=$homeDir}
    if($Options){$parameters.ArgumentList=$Options}
    $proc=Start-Process @parameters
    $output=Get-Content -LiteralPath $log -Raw -Encoding UTF8
    if($ExpectedFailure){
        Assert-Setup ($proc.ExitCode -eq 1 -and $output -match $ExpectedFailure) "Expected refusal ($ExpectedFailure), got $output"
    }else{Assert-Setup ($proc.ExitCode -eq 0) "Exit $($proc.ExitCode) $output"}
}
function Assert-Registration([string]$Folder,[string]$Expected,[bool]$Desktop,[switch]$Legacy) {
    $name=if($Legacy){$product}else{'Proxy Port Manager'}
    $shortcut=Join-Path $homeDir "Desktop\$name.lnk"
    $menu=Join-Path $homeDir "$name.lnk"
    if(!$Legacy){
        Assert-Setup (!(Test-Path "$homeDir\Desktop\$product.lnk") -and !(Test-Path "$homeDir\$product.lnk")) 'Stale shortcut names'
    }
    $key=Get-ItemProperty -LiteralPath $registry
    Assert-Setup ($key.DisplayName -eq $name) 'Unexpected program name'
    Assert-Setup ($key.InstallLocation -eq $Folder -and $key.DisplayVersion -eq $Expected) 'Wrong installation registration'
    Assert-Setup ($key.UninstallString -eq ('"'+$Folder+'\ProxyPortManager.exe" --uninstall')) 'Wrong uninstaller path'
    Assert-Setup ((Test-Path -LiteralPath $shortcut) -eq $Desktop) 'Unexpected desktop shortcut'
    $shell=New-Object -ComObject WScript.Shell
    foreach($path in $menu,$shortcut){
        if($path -eq $shortcut -and !$Desktop){continue}
        Assert-Setup ((Test-Path -LiteralPath $path) -and $shell.CreateShortcut($path).TargetPath -eq "$Folder\ProxyPortManager.exe") 'Shortcut target mismatch'
    }
}
try {
    $env:PPM_SETUP_TEST_ID=$id
    $env:PPM_SETUP_TEST_DRIVE_ROOT=$secondDrive
    $env:PPM_SETUP_TEST_DESKTOP=$null
    $env:PPM_SETUP_TEST_DESTINATION=$null
    New-Item -Path $homeDir -ItemType Directory -Force | Out-Null
    Write-Output "Sandbox $homeDir"
    Invoke-Package "$baseline\ProxyPortManager-$Old-Setup.exe"
    Assert-Registration $legacyProgram $Old $true -Legacy
    $original=(Read-Activation).Current
    Set-Content -LiteralPath "$data\profiles\$($original.Id)\sample.txt" -Value 'retain-stored-configuration'
    Write-Output 'PASS legacy installation'
    $env:PPM_SETUP_TEST_DESTINATION=$data
    Invoke-Package $setup -ExpectedFailure 'FAILED'
    $env:PPM_SETUP_TEST_DESTINATION=$homeDir
    Invoke-Package $setup -ExpectedFailure 'FAILED'
    $env:PPM_SETUP_TEST_DESTINATION=$null
    $blocker=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,29881)
    $blocker.Start()
    try {Invoke-Package $setup -ExpectedFailure 'FAILED'} finally {$blocker.Stop()}
    Assert-Registration $legacyProgram $Old $true -Legacy
    Assert-Setup ((Read-Activation).Current.Id -eq $original.Id) 'Failed probe changed activation'
    Write-Output 'PASS path checks and failed startup preserved old version'
    Invoke-Package $setup
    Assert-Registration $program $Version $true
    $upgraded=Read-Activation
    Assert-Setup ($upgraded.Current.Version -eq $Version) 'Wrong activation version'
    $slot=Join-Path $program "versions\$($upgraded.Current.Id)"
    foreach($file in $setup,"$program\ProxyPortManager.exe","$slot\ProxyPortManager.exe","$slot\ppm.exe"){
        Assert-Setup ((Get-Item -LiteralPath $file).VersionInfo.ProductVersion -eq $Version) "Wrong product version in $file"
    }
    Assert-Setup ((Get-Content "$slot\desktop-version.txt") -eq $Version) 'Wrong desktop version'
    Write-Output "PASS Setup, launcher, desktop, CLI and activation match $Version"
    Assert-Setup ($upgraded.Previous.Id -eq $original.Id) 'Upgrade lost rollback'
    Assert-Setup ((Get-Content "$data\profiles\$($upgraded.Current.Id)\sample.txt") -eq 'retain-stored-configuration') 'Upgrade lost profile'
    Write-Output 'PASS upgrade with neutral name and profile retention'
    Set-Content -LiteralPath "$program\versions\$($upgraded.Current.Id)\desktop-version.txt" -Value 'damaged'
    Invoke-Package $setup
    $fixed=Read-Activation
    Assert-Setup ((Get-Content "$program\versions\$($fixed.Current.Id)\desktop-version.txt") -eq $Version) 'Repair did not replace damaged file'
    Assert-Setup ($fixed.Previous.Id -eq $original.Id) 'Repair consumed rollback'
    Invoke-Package "$program\ProxyPortManager.exe" -Options ('--update "'+$baseline+'\ProxyPortManager-'+$Old+'.ppm"') -ExpectedFailure 'FAILED'
    Write-Output 'PASS same-version repair and downgrade refusal'
    $env:PPM_SETUP_TEST_DESTINATION=$custom
    $env:PPM_SETUP_TEST_DESKTOP='0'
    Invoke-Package $setup
    Assert-Registration $custom $Version $false
    Assert-Setup (!(Test-Path -LiteralPath $program)) 'Old program directory was not retired'
    Invoke-Package "$custom\ProxyPortManager.exe" -Options '--rollback'
    Assert-Registration $legacyProgram $Old $false
    Assert-Setup (!(Test-Path -LiteralPath $custom)) 'Moved installation still present'
    Write-Output 'PASS directory change, shortcut preference and legacy rollback'
    $env:PPM_SETUP_TEST_DESKTOP='1'
    Invoke-Package $setup
    Assert-Registration $custom $Version $true
    Invoke-Package "$custom\ProxyPortManager.exe" -Options '--uninstall'
    Assert-Setup (!(Test-Path $custom) -and !(Test-Path "$homeDir\Desktop\Proxy Port Manager.lnk") -and !(Test-Path $registry)) 'Uninstall incomplete'
    Assert-Setup ((Get-Content "$data\profiles\$((Read-Activation).Current.Id)\sample.txt") -eq 'retain-stored-configuration') 'Uninstall changed profile'
    Invoke-Package $setup
    Assert-Registration $custom $Version $true
    Invoke-Package "$custom\ProxyPortManager.exe" -Options '--uninstall'
    Write-Output 'PASS upgrade into custom directory, uninstall, reinstall with retained data'
    if((Resolve-Path -LiteralPath $secondDrive).Path -eq (Join-Path $release "wizard-review\$id")){
        Remove-Item -LiteralPath $secondDrive -Force
    }
    if($id -match '^[0-9a-f]{32}$' -and (Resolve-Path -LiteralPath $homeDir).Path -eq (Join-Path $env:LOCALAPPDATA "$product\qa-m4\$id")){
        Remove-Item -LiteralPath $homeDir -Recurse -Force
    }
} finally {
    foreach($name in $previous.Keys){[Environment]::SetEnvironmentVariable($name,$previous[$name],'Process')}
}
