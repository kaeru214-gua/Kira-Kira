#requires -Version 7
param([Parameter(Mandatory)][string]$Runtime)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$out=Join-Path $root 'artifacts\public'
$project=Join-Path $root 'kirakira.WPF\kirakira.WPF.csproj'
$msbuild=Get-Item 'C:\Program Files\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\MSBuild.exe'|Select-Object -Last 1
if(!$msbuild){throw 'MSBuild missing'}
$expected='B280F2D2727A3361E6D30B3A86DDEF17F2422196F0EC455FE1EFC03A6552E0D1'
if((Get-FileHash -LiteralPath $Runtime).Hash -ne $expected){throw 'Unexpected runtime'}
if(Test-Path -LiteralPath "$out\.exclude-from-release"){throw 'Not a public build directory'}
& $msbuild.FullName $project /m:3 /nologo /v:q /p:Configuration=Release "/p:OutDir=$out\" /p:Platform=AnyCPU
if($LASTEXITCODE -or (Test-Path -LiteralPath "$out\.exclude-from-release")){throw 'Public build failed'}
$destination=Join-Path $out 'lib\record-runtime.zip'
if(!(Test-Path -LiteralPath $destination) -or (Get-FileHash -LiteralPath $destination).Hash -ne $expected){
    Copy-Item -LiteralPath $Runtime -Destination $destination -Force
}
& "$PSScriptRoot\regression.ps1" -Output $out
Write-Host "Check the distribution file list before packaging $out"
