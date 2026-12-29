param([string]$Game = 'D:\SteamLibrary\steamapps\common\RWBY_GE')
$ErrorActionPreference='Stop'
$csc="$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
$managed=Join-Path $Game 'rwby-ge_Data\Managed'
$refs='mscorlib','UnityEngine','UnityEngine.UI','Assembly-CSharp','Assembly-CSharp-firstpass','Photon3Unity3D'
$arguments=$refs | ForEach-Object { '/r:'+(Join-Path $managed "$_.dll") }
$cleanAsm=Join-Path $Game 'backup\Managed\Assembly-CSharp.dll'
if(Test-Path "$PSScriptRoot\backup\Managed\Assembly-CSharp.dll") { $cleanAsm="$PSScriptRoot\backup\Managed\Assembly-CSharp.dll" }
if(Test-Path $cleanAsm) { $arguments=$arguments -replace [regex]::Escape((Join-Path $managed 'Assembly-CSharp.dll')),$cleanAsm }

# 1. Compila FarewellLoader.dll (Mod Loader In-Game proprietario em Managed\)
$loaderSrc=Join-Path $PSScriptRoot 'loader\FarewellLoader.cs'
& $csc /nologo /target:library /nostdlib+ /optimize+ "/out:$PSScriptRoot\pacote\FarewellLoader.dll" $arguments $loaderSrc
if($LASTEXITCODE) { throw 'Falha na compilação de FarewellLoader.dll' }

# 2. Compila farewell.dll (Core do Farewell em Plugins\)
$source=Get-ChildItem "$PSScriptRoot\src\*.cs" | ForEach-Object FullName
& $csc /nologo /target:library /nostdlib+ /optimize+ "/out:$PSScriptRoot\pacote\farewell.dll" $arguments $source
if($LASTEXITCODE) { throw 'Falha na compilação de farewell.dll' }
