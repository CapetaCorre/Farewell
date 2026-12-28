param([string]$Game = 'D:\SteamLibrary\steamapps\common\RWBY_GE')
$ErrorActionPreference='Stop'
$managed=Join-Path $Game 'rwby-ge_Data\Managed'
$refs='mscorlib','UnityEngine','UnityEngine.UI','Assembly-CSharp','Assembly-CSharp-firstpass','Photon3Unity3D','gvkModAPI'
$arguments=$refs | ForEach-Object { '/r:'+(Join-Path $managed "$_.dll") }
$arguments=$arguments -replace 'rwby-ge_Data\\Managed\\Assembly-CSharp.dll','backup\Managed\Assembly-CSharp.dll'
$source=Get-ChildItem "$PSScriptRoot\src\*.cs" | ForEach-Object FullName
& "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /target:library /nostdlib+ /optimize+ "/out:$PSScriptRoot\pacote\farewell.dll" $arguments $source
if($LASTEXITCODE) { throw 'Falha na compilação' }
