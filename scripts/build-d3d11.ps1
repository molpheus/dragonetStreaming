param([string]$OutputDirectory="artifacts/d3d11-native")
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$installation){throw 'Visual Studio C++ x64 build tools and Windows SDK are required for D3D11 preview.'}
$out=[IO.Path]::GetFullPath((Join-Path $root $OutputDirectory));New-Item -ItemType Directory -Force $out | Out-Null
$source=Join-Path $root 'src/Dragonet.Output.WinUI/Interop/Presenter.cpp'
$setup=Join-Path $installation 'VC/Auxiliary/Build/vcvars64.bat'
$commandFile=Join-Path $out 'build.cmd'
@"
@echo off
call "$setup" >nul
if errorlevel 1 exit /b 1
cl /nologo /LD /EHsc /W4 /WX /O2 /MT "$source" /Fo"$out\Presenter.obj" /link /OUT:"$out\DragonetD3D11.dll" /IMPLIB:"$out\DragonetD3D11.lib" d3d11.lib dxgi.lib
"@ | Set-Content -LiteralPath $commandFile -Encoding ascii
& $env:ComSpec /d /c $commandFile
if($LASTEXITCODE -ne 0){throw 'D3D11 native presenter build failed'}
