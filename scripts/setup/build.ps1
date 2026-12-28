param(
  [Parameter(Mandatory=$true)][string]$Package,
  [Parameter(Mandatory=$true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
  [string]$OutputDirectory=''
)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. "$root\scripts\release.ps1"
$Package=[IO.Path]::GetFullPath($Package)
Test-OwyRelease $Package
$info=Get-Content "$Package\release-info.json" -Raw | ConvertFrom-Json
if($info.target -notin 'win-arm64','win-x64'){throw 'Invalid Windows target'}
if(!$OutputDirectory){$OutputDirectory=Join-Path $root 'artifacts\setup'}
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$target=Join-Path $OutputDirectory "OWY-$Version-$($info.target)-Setup.exe"
if(Test-Path $target){throw 'Output exists'}
$cache=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{"$env:USERPROFILE\.nuget\packages"}
$sdk="$root\.tools\dotnet"
$compiler="$sdk\sdk\$($info.dotnet_sdk)\Roslyn\bincore\csc.dll"
$python="$root\.tools\python3139\python.exe"
$payload=Join-Path $OutputDirectory ([Guid]::NewGuid().ToString('N')+'.zip')
try{
  & $python -B "$PSScriptRoot\payload.py" $Package $cache $payload $Version
  if($LASTEXITCODE){throw 'Cannot resolve pinned runtime files'}
  $fx="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
  $refs='mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Net.Http','System.Web.Extensions','System.IO.Compression','System.IO.Compression.FileSystem','Microsoft.CSharp'|ForEach-Object {"/reference:$fx\$_.dll"}
  & "$sdk\dotnet.exe" $compiler /nologo /noconfig /nostdlib /deterministic /optimize+ /debug- /platform:anycpu /target:winexe /codepage:65001 @refs "/win32icon:$root\assets\OWY.ico" "/resource:$payload,payload" "/out:$target" "$PSScriptRoot\Setup.cs" "$PSScriptRoot\Window.cs"
  if($LASTEXITCODE){throw 'Installer compilation failed'}
  Get-FileHash -LiteralPath $target -Algorithm SHA256
}finally{
  if(Test-Path $payload){Remove-Item -LiteralPath $payload}
}
