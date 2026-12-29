param([string]$Game = 'D:\SteamLibrary\steamapps\common\RWBY_GE')
$ErrorActionPreference='Stop'
$csc="$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
$managed=Join-Path $Game 'rwby-ge_Data\Managed'
if(!(Test-Path $csc)) { throw "csc.exe nao encontrado em: $csc (requer .NET Framework 4.x)" }
if(!(Test-Path (Join-Path $managed 'UnityEngine.dll'))) { throw "Pasta do jogo invalida: $Game (use -Game 'C:\caminho\RWBY_GE')" }
$coreDeps=Join-Path $PSScriptRoot 'deps\Core'
$harmonyDll=Join-Path $coreDeps '0Harmony.dll'
if(!(Test-Path $harmonyDll)) {
    throw "0Harmony.dll nao encontrado em: $harmonyDll"
}

$baseRefs='mscorlib','System','System.Core'
$bootArgs=($baseRefs | ForEach-Object { '/r:'+(Join-Path $managed "$_.dll") }) + @('/r:'+$harmonyDll)

$refs='mscorlib','System','System.Core','UnityEngine','UnityEngine.UI','Assembly-CSharp','Assembly-CSharp-firstpass','Photon3Unity3D'
$arguments=($refs | ForEach-Object { '/r:'+(Join-Path $managed "$_.dll") }) + @('/r:'+$harmonyDll)

$cleanAsm=Join-Path $Game 'backup\Managed\Assembly-CSharp.dll'
if(Test-Path "$PSScriptRoot\backup\Managed\Assembly-CSharp.dll") { $cleanAsm="$PSScriptRoot\backup\Managed\Assembly-CSharp.dll" }
if(Test-Path $cleanAsm) { $arguments=$arguments -replace [regex]::Escape((Join-Path $managed 'Assembly-CSharp.dll')),$cleanAsm }
$refAsm=Join-Path $managed 'Assembly-CSharp.dll'
if(Test-Path $cleanAsm) { $refAsm=$cleanAsm }
if(!(Test-Path $refAsm)) { throw "Assembly-CSharp.dll de referencia nao encontrado em: $refAsm" }
Write-Host "Referencia Assembly-CSharp: $refAsm"

# 1. Compila FarewellBootstrap.dll (Entrypoint Doorstop 4.x em Farewell\Core\, sem depender de UnityEngine!)
$bootSrc=Join-Path $PSScriptRoot 'loader\FarewellBootstrap.cs'
& $csc /nologo /noconfig /target:library /nostdlib+ /optimize+ "/out:$PSScriptRoot\pacote\FarewellBootstrap.dll" $bootArgs $bootSrc
if($LASTEXITCODE) { throw 'Falha na compilação de FarewellBootstrap.dll' }

# 2. Compila FarewellLoader.dll (Mod Loader In-Game em Farewell\Core\)
$loaderSrc=Join-Path $PSScriptRoot 'loader\FarewellLoader.cs'
& $csc /nologo /noconfig /target:library /nostdlib+ /optimize+ "/out:$PSScriptRoot\pacote\FarewellLoader.dll" $arguments $loaderSrc
if($LASTEXITCODE) { throw 'Falha na compilação de FarewellLoader.dll' }

# 3. Compila farewell.dll (Core do Farewell em Plugins\)
$source=Get-ChildItem "$PSScriptRoot\src\*.cs" | ForEach-Object FullName
& $csc /nologo /noconfig /target:library /nostdlib+ /optimize+ "/out:$PSScriptRoot\pacote\farewell.dll" $arguments $source
if($LASTEXITCODE) { throw 'Falha na compilação de farewell.dll' }
