param([string]$CorePath)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot '..\m1\build.ps1') -M2 -CorePath $CorePath
