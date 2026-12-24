param(
  [string]$JavaHome = $env:JAVA_HOME,
  [string]$AndroidJar = "$env:ANDROID_HOME\platforms\android-35\android.jar",
  [string]$BuildTools = "$env:ANDROID_HOME\build-tools\35.0.0",
  [switch]$PathCheck,
  [switch]$Desktop,
  [switch]$Gateway
)
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '..\.local\companion'
if ($Gateway) {
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    Push-Location (Join-Path $PSScriptRoot 'gateway')
    try {
        & go build -trimpath -o "$out\ppm-gateway.exe" .
        if ($LASTEXITCODE -ne 0) { throw 'Failed to build the MuMu gateway.' }
    } finally { Pop-Location }
    return
}
$key = "$out\lab-debug.jks"
if ($Desktop) { $out = Join-Path $out 'desktop' }
$bin = Join-Path $JavaHome 'bin'
$stage = Join-Path $out ([guid]::NewGuid().ToString('N'))
$classes = Join-Path $stage 'classes'
$dex = Join-Path $stage 'dex'
New-Item -ItemType Directory -Path $classes,$dex -Force | Out-Null
function Invoke-AndroidBuildStep([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE" }
}
$java = Join-Path $bin 'java.exe'
$source = if ($PathCheck) { Join-Path $PSScriptRoot 'check' } else { $PSScriptRoot }
$apkName = if ($PathCheck) { 'ppm-path-check.apk' } else { 'ppm-lab.apk' }
$files = (Get-ChildItem $source -Filter '*.java' -File).FullName
Invoke-AndroidBuildStep "$bin\javac.exe" (@('--release','8','-encoding','UTF-8','-classpath',$AndroidJar,'-d',$classes) + $files)
Invoke-AndroidBuildStep "$bin\jar.exe" @('cf',"$stage\input.jar",'-C',$classes,'.')
Invoke-AndroidBuildStep $java @('-cp',"$BuildTools\lib\d8.jar",'com.android.tools.r8.D8','--min-api','29','--lib',$AndroidJar,'--output',$dex,"$stage\input.jar")
Invoke-AndroidBuildStep "$BuildTools\aapt2.exe" @('link','-I',$AndroidJar,'--manifest',"$source\AndroidManifest.xml",'-o',"$stage\plain.apk")
Invoke-AndroidBuildStep "$bin\jar.exe" @('uf',"$stage\plain.apk",'-C',$dex,'classes.dex')
Invoke-AndroidBuildStep "$BuildTools\zipalign.exe" @('-f','4',"$stage\plain.apk","$stage\aligned.apk")
if (!(Test-Path -LiteralPath $key)) {
    Invoke-AndroidBuildStep "$bin\keytool.exe" @('-genkeypair','-keystore',$key,'-storepass','android','-alias','lab','-dname','CN=PPM local test only','-keyalg','RSA','-validity','365')
}
$signer = "$BuildTools\lib\apksigner.jar"
Invoke-AndroidBuildStep $java @('-jar',$signer,'sign','--ks',$key,'--ks-pass','pass:android','--out',"$stage\lab.apk","$stage\aligned.apk")
Invoke-AndroidBuildStep $java @('-jar',$signer,'verify',"$stage\lab.apk")
Copy-Item -LiteralPath "$stage\lab.apk" -Destination "$out\$apkName" -Force
Get-Item "$out\$apkName" | Select-Object FullName,Length
