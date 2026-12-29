param(
    [string]$Game = 'D:\SteamLibrary\steamapps\common\RWBY_GE'
)
$ErrorActionPreference = 'Stop'
$ExpectedCleanSha256 = '3939DA8A453D2C99DBD329AC4F371CBA82338FA427DF0EBAAB13233F2713EEB2'

# 1. Verifica se rwby-ge.exe esta fechado
$running = Get-Process -Name 'rwby-ge' -ErrorAction SilentlyContinue
if ($running) {
    throw 'Feche o jogo (rwby-ge.exe) antes de executar install-m1.ps1!'
}

$managedDir = Join-Path $Game 'rwby-ge_Data\Managed'
$pluginsDir = Join-Path $Game 'rwby-ge_Data\Plugins'
$farewellDir = Join-Path $Game 'rwby-ge_Data\Farewell'
$coreDir = Join-Path $farewellDir 'Core'
$cleanAsm = Join-Path $Game 'backup\Managed\Assembly-CSharp.dll'
$depsCore = Join-Path $PSScriptRoot 'deps\Core'
$doorstopX86 = Join-Path $PSScriptRoot 'deps\doorstop\x86\winhttp.dll'
$pacoteDir = Join-Path $PSScriptRoot 'pacote'

if (!(Test-Path $cleanAsm)) {
    throw "Base limpa nao encontrada em: $cleanAsm"
}
$cleanHash = (Get-FileHash -Path $cleanAsm -Algorithm SHA256).Hash
if ($cleanHash -ne $ExpectedCleanSha256) {
    throw "SHA-256 de backup\Managed\Assembly-CSharp.dll invalido! Esperado=$ExpectedCleanSha256 Obtido=$cleanHash"
}
if (!(Test-Path $doorstopX86)) {
    throw "Doorstop x86 winhttp.dll nao encontrado em: $doorstopX86"
}
if (!(Test-Path (Join-Path $depsCore '0Harmony.dll'))) {
    throw "0Harmony.dll nao encontrado em: $depsCore"
}

Write-Host "[1/6] Base limpa validada (SHA-256: $cleanHash)"

# 2. Restaura Assembly-CSharp.dll virgem e remove FarewellLoader.dll legado de Managed\
$liveAsm = Join-Path $managedDir 'Assembly-CSharp.dll'
Copy-Item -Path $cleanAsm -Destination $liveAsm -Force
$liveHash = (Get-FileHash -Path $liveAsm -Algorithm SHA256).Hash
if ($liveHash -ne $ExpectedCleanSha256) {
    throw "Falha ao restaurar Assembly-CSharp.dll limpo!"
}
$legacyLoader = Join-Path $managedDir 'FarewellLoader.dll'
if (Test-Path $legacyLoader) {
    Remove-Item -Path $legacyLoader -Force
    Write-Host "  Removido Managed\FarewellLoader.dll legado (agora em Farewell\Core\)"
}
Write-Host "[2/6] Assembly-CSharp.dll restaurado para a base limpa Steam (zero patch IL)."

# 3. Compila FarewellBootstrap.dll + FarewellLoader.dll + farewell.dll
& powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'build.ps1') -Game $Game
if ($LASTEXITCODE -ne 0) {
    throw 'build.ps1 falhou!'
}
Write-Host "[3/6] Compilacao M1 concluida (exit 0)."

# 4. Instala Doorstop v4.4.0 x86 + doorstop_config.ini na raiz do jogo
Copy-Item -Path $doorstopX86 -Destination (Join-Path $Game 'winhttp.dll') -Force
$doorstopIni = @"
[General]
enabled=true
target_assembly=rwby-ge_Data\Farewell\Core\FarewellBootstrap.dll
redirect_output_log=false
ignore_disable_switch=false

[UnityMono]
dll_search_path_override=
debug_enabled=false
debug_address=127.0.0.1:10000
debug_suspend=false
"@
[System.IO.File]::WriteAllText((Join-Path $Game 'doorstop_config.ini'), $doorstopIni, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "[4/6] Doorstop v4.4.0 x86 (winhttp.dll + doorstop_config.ini) instalado."

# 5. Instala Farewell\Core\ (isolado de Plugins\) e Plugins\
New-Item -ItemType Directory -Path $coreDir -Force | Out-Null
New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $farewellDir 'Mods') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $farewellDir 'Accessories') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $farewellDir 'Skins') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $farewellDir 'Photos') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $farewellDir 'Textures') -Force | Out-Null

Get-ChildItem -Path $depsCore -Filter '*.dll' | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $coreDir $_.Name) -Force
}
Copy-Item -Path (Join-Path $pacoteDir 'FarewellBootstrap.dll') -Destination (Join-Path $coreDir 'FarewellBootstrap.dll') -Force
Copy-Item -Path (Join-Path $pacoteDir 'FarewellLoader.dll') -Destination (Join-Path $coreDir 'FarewellLoader.dll') -Force

$pluginAssets = @(
    'farewell.dll',
    'Farewell.hlsl',
    'FarewellNeural.bin',
    'farewell_description.txt',
    'Farewell.png',
    'Farewell-Weiss.png',
    'Farewell-Blake.png',
    'Farewell-Yang.png'
)
foreach ($asset in $pluginAssets) {
    $srcAsset = Join-Path $pacoteDir $asset
    if (Test-Path $srcAsset) {
        Copy-Item -Path $srcAsset -Destination (Join-Path $pluginsDir $asset) -Force
    }
}
Write-Host "[5/6] Farewell\Core\ e Plugins\ atualizados."

# 6. Gera pacote distribuivel 1-Zip (sem nenhum binario da Unity/Steam!)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stage = Join-Path $env:TEMP ('farewell_m1_stage_' + [Guid]::NewGuid().ToString('N'))
try {
    $stageCore = Join-Path $stage 'rwby-ge_Data\Farewell\Core'
    $stagePlugins = Join-Path $stage 'rwby-ge_Data\Plugins'
    New-Item -ItemType Directory -Path $stageCore, $stagePlugins -Force | Out-Null
    Copy-Item -Path $doorstopX86 -Destination (Join-Path $stage 'winhttp.dll') -Force
    [System.IO.File]::WriteAllText((Join-Path $stage 'doorstop_config.ini'), $doorstopIni, (New-Object System.Text.UTF8Encoding($false)))
    Get-ChildItem -Path $coreDir -Filter '*.dll' | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $stageCore $_.Name) -Force
    }
    foreach ($asset in $pluginAssets) {
        $srcAsset = Join-Path $pacoteDir $asset
        if (Test-Path $srcAsset) {
            Copy-Item -Path $srcAsset -Destination (Join-Path $stagePlugins $asset) -Force
        }
    }
    $zipPath = Join-Path $pacoteDir 'Farewell_M1_1Zip.zip'
    if (Test-Path $zipPath) { Remove-Item -Path $zipPath -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath)
    Write-Host "[6/6] Pacote 1-Zip gerado: $zipPath ($((Get-Item $zipPath).Length) bytes)"
}
finally {
    if (Test-Path $stage) { Remove-Item -Path $stage -Recurse -Force }
}
