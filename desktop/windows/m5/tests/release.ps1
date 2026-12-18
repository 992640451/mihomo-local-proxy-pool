# Run with Windows PowerShell 5.1 so the installed .NET Framework launcher
# verifies the exact update package. Do not run its activation or update code.
param([string]$Version="1.7.0")
$ErrorActionPreference='Stop'
if($Version -notmatch '^\d+\.\d+\.\d+$'){throw 'Expected x.y.z'}
$dist=(Resolve-Path "$PSScriptRoot\..\..\..\..\.artifacts\windows-m5").Path
$package="$dist\ProxyPortManager-$Version.ppm"
$setup="$dist\ProxyPortManager-$Version-Setup.exe"
foreach($file in $package,$setup){
    if((Get-FileHash -LiteralPath $file).Hash -ne (Get-Content -LiteralPath "$file.sha256").Split(' ')[0]){throw 'Digest mismatch'}
}
$stable="$env:LOCALAPPDATA\Programs\Proxy Port Manager M4\ProxyPortManager.exe"
if(Test-Path -LiteralPath $stable){
    $launcher=[Reflection.Assembly]::LoadFrom($stable)
    $method=$launcher.GetType('ProxyPortManager.Package').GetMethod('Read',[Reflection.BindingFlags]'NonPublic,Static')
    $inputFile=[IO.File]::OpenRead($package)
    try{$null=$method.Invoke($null,@($inputFile))}finally{$inputFile.Dispose()}
    'PASS installed M4 launcher accepts the M5 publisher, platform and archive digest'
}
$old=$env:PPM_SETUP_TEST_ID
$env:PPM_SETUP_TEST_ID=[Guid]::NewGuid().ToString('N')
$qa="$env:LOCALAPPDATA\Proxy Port Manager M4\qa-m4\$env:PPM_SETUP_TEST_ID"
$exe="$qa\Programs\Proxy Port Manager M4\ProxyPortManager.exe"
try{
    if(Test-Path -LiteralPath $qa){throw 'Unexpected test path'}
    $proc=Start-Process -FilePath $setup -WindowStyle Hidden -Wait -PassThru
    if($proc.ExitCode -ne 0){throw 'Sandbox setup failed'}
    $slot=(Get-Content "$qa\Proxy Port Manager M4\desktop-m4\activation.json" -Raw|ConvertFrom-Json).Current
    if($slot.Version -ne $Version){throw 'Version mismatch'}
    $app="$qa\Programs\Proxy Port Manager M4\versions\$($slot.Id)"
    foreach($f in Get-ChildItem "$dist\build\payload" -Recurse -File){
        $installed=$f.FullName.Replace("$dist\build\payload",$app)
        if((Get-FileHash -LiteralPath $installed).Hash -ne (Get-FileHash -LiteralPath $f.FullName).Hash){throw 'File mismatch'}
    }
    $shell=New-Object -ComObject WScript.Shell
    foreach($dir in $qa,"$qa\Desktop"){
        $link=$shell.CreateShortcut("$dir\Proxy Port Manager M4.lnk")
        if($link.TargetPath -ne $exe){throw 'Incorrect shortcut target'}
    }
    'PASS sandbox installation of production setup, exact files and both shortcuts'
}finally{
    try{
        if(Test-Path -LiteralPath $exe){
            $proc=Start-Process -FilePath $exe -ArgumentList '--uninstall' -WindowStyle Hidden -Wait -PassThru
            if($proc.ExitCode -ne 0 -or (Test-Path $exe)){throw 'Sandbox uninstall failed'}
        }
    }finally{$env:PPM_SETUP_TEST_ID=$old}
}
