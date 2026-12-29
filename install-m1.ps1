param(
    [string]$Game = 'D:\SteamLibrary\steamapps\common\RWBY_GE',
    [switch]$AllowUnknownAssembly
)
$ErrorActionPreference = 'Stop'
$ExpectedCleanSha256 = '3939DA8A453D2C99DBD329AC4F371CBA82338FA427DF0EBAAB13233F2713EEB2'

# Ordem deste script: valida tudo, compila, e so depois escreve na pasta do jogo.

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

if (!(Test-Path $managedDir)) {
    throw "Pasta do jogo invalida: $Game (use -Game 'C:\caminho\RWBY_GE')"
}

# Primeiro olha o arquivo que esta no jogo. O backup so e exigido quando ele nao e a base limpa.
$liveAsm = Join-Path $managedDir 'Assembly-CSharp.dll'
if (!(Test-Path $liveAsm)) {
    throw "Assembly-CSharp.dll nao encontrado em: $managedDir"
}
$liveHash = (Get-FileHash -Path $liveAsm -Algorithm SHA256).Hash
$needRestore = ($liveHash -ne $ExpectedCleanSha256)
if ($needRestore) {
    if (Test-Path $cleanAsm) {
        $cleanHash = (Get-FileHash -Path $cleanAsm -Algorithm SHA256).Hash
        if ($cleanHash -ne $ExpectedCleanSha256) {
            throw "SHA-256 de backup\Managed\Assembly-CSharp.dll invalido! Esperado=$ExpectedCleanSha256 Obtido=$cleanHash"
        }
    }
    elseif ($AllowUnknownAssembly) {
        $needRestore = $false
        Write-Warning "Assembly-CSharp.dll com SHA-256 desconhecido ($liveHash) e sem backup. Seguindo sem restaurar (-AllowUnknownAssembly). Se o arquivo tiver patch do GVK ou do install-loader.ps1, o resultado e imprevisivel."
    }
    else {
        throw "Managed\Assembly-CSharp.dll nao e a base limpa conhecida (SHA-256 $liveHash) e nao ha backup em $cleanAsm - na Steam use 'Verificar integridade dos arquivos do jogo' e rode de novo, ou use -AllowUnknownAssembly por sua conta."
    }
}
elseif (Test-Path $cleanAsm) {
    $cleanHash = (Get-FileHash -Path $cleanAsm -Algorithm SHA256).Hash
    if ($cleanHash -ne $ExpectedCleanSha256) {
        Write-Warning "O backup em $cleanAsm nao e a base limpa conhecida (SHA-256 $cleanHash). O build.ps1 usa esse arquivo como referencia quando ele existe. Apague ou troque esse backup se a compilacao falhar."
    }
}
if (!(Test-Path $doorstopX86)) {
    throw "Doorstop x86 winhttp.dll nao encontrado em: $doorstopX86"
}
if (!(Test-Path (Join-Path $depsCore '0Harmony.dll'))) {
    throw "0Harmony.dll nao encontrado em: $depsCore"
}

if ($needRestore) {
    Write-Host "[1/6] Assembly-CSharp.dll do jogo esta modificado (SHA-256: $liveHash). Backup limpo validado, sera restaurado depois da compilacao."
}
elseif ($liveHash -eq $ExpectedCleanSha256) {
    Write-Host "[1/6] Assembly-CSharp.dll do jogo ja e a base limpa (SHA-256: $liveHash). Nada a restaurar."
}
else {
    Write-Host "[1/6] Assembly-CSharp.dll desconhecido aceito por -AllowUnknownAssembly. Nada sera restaurado."
}

# 2. Compila FarewellBootstrap.dll + FarewellLoader.dll + farewell.dll (antes de mexer no jogo)
& powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'build.ps1') -Game $Game
if ($LASTEXITCODE -ne 0) {
    throw 'build.ps1 falhou! Nada foi alterado na pasta do jogo.'
}

$requiredCore = @('FarewellBootstrap.dll', 'FarewellLoader.dll')
$requiredAssets = @('farewell.dll', 'Farewell.hlsl')
$optionalAssets = @(
    'FarewellNeural.bin',
    'farewell_description.txt',
    'Farewell.png',
    'Farewell-Weiss.png',
    'Farewell-Blake.png',
    'Farewell-Yang.png'
)
foreach ($asset in ($requiredCore + $requiredAssets)) {
    $srcAsset = Join-Path $pacoteDir $asset
    if (!(Test-Path $srcAsset)) {
        throw "Arquivo obrigatorio ausente na pasta pacote: $asset (nada foi alterado na pasta do jogo)"
    }
}
$pluginAssets = $requiredAssets + $optionalAssets
Write-Host "[2/6] Compilacao M1 concluida (exit 0) e arquivos obrigatorios conferidos."

# 3. Restaura Assembly-CSharp.dll virgem (so se preciso) e remove FarewellLoader.dll legado de Managed\
if ($needRestore) {
    Copy-Item -Path $cleanAsm -Destination $liveAsm -Force
    $liveHash = (Get-FileHash -Path $liveAsm -Algorithm SHA256).Hash
    if ($liveHash -ne $ExpectedCleanSha256) {
        throw "Falha ao restaurar Assembly-CSharp.dll limpo!"
    }
    Write-Host "  Assembly-CSharp.dll restaurado para a base limpa Steam (zero patch IL)."
}
elseif (($liveHash -eq $ExpectedCleanSha256) -and !(Test-Path $cleanAsm)) {
    New-Item -ItemType Directory -Path (Split-Path $cleanAsm) -Force | Out-Null
    Copy-Item -Path $liveAsm -Destination $cleanAsm
    Write-Host "  Backup da base limpa criado em: $cleanAsm"
}
$legacyLoader = Join-Path $managedDir 'FarewellLoader.dll'
if (Test-Path $legacyLoader) {
    Remove-Item -Path $legacyLoader -Force
    Write-Host "  Removido Managed\FarewellLoader.dll legado (agora em Farewell\Core\)"
}
Write-Host "[3/6] Managed\ conferido."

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
foreach ($asset in $requiredCore) {
    Copy-Item -Path (Join-Path $pacoteDir $asset) -Destination (Join-Path $coreDir $asset) -Force
}

foreach ($asset in $requiredAssets) {
    Copy-Item -Path (Join-Path $pacoteDir $asset) -Destination (Join-Path $pluginsDir $asset) -Force
}
foreach ($asset in $optionalAssets) {
    $srcAsset = Join-Path $pacoteDir $asset
    if (Test-Path $srcAsset) {
        Copy-Item -Path $srcAsset -Destination (Join-Path $pluginsDir $asset) -Force
    }
    else {
        Write-Warning "Opcional ausente, pulado: $asset"
    }
}

# anims.ini do pacote: so para skins que ja tem pasta no jogo, sem sobrescrever.
# Nao criar a pasta da skin aqui: o catalogo (src/Skins.cs) lista toda subpasta de
# Farewell\Skins, entao uma pasta so com anims.ini viraria uma skin vazia no menu.
$pkgSkins = Join-Path $pacoteDir 'Skins'
$gameSkins = Join-Path $farewellDir 'Skins'
if (Test-Path $pkgSkins) {
    Get-ChildItem -Path $pkgSkins -Directory | ForEach-Object {
        $srcIni = Join-Path $_.FullName 'anims.ini'
        $dstSkin = Join-Path $gameSkins $_.Name
        $dstIni = Join-Path $dstSkin 'anims.ini'
        if ((Test-Path $srcIni) -and (Test-Path $dstSkin -PathType Container) -and !(Test-Path $dstIni)) {
            Copy-Item -Path $srcIni -Destination $dstIni
            Write-Host "  anims.ini instalado para a skin $($_.Name)"
        }
    }
}
Write-Host "[5/6] Farewell\Core\ e Plugins\ atualizados."

# 6. Gera pacote distribuivel 1-Zip a partir do repositorio (sem nenhum binario da Unity/Steam!)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stage = Join-Path $env:TEMP ('farewell_m1_stage_' + [Guid]::NewGuid().ToString('N'))
try {
    $stageCore = Join-Path $stage 'rwby-ge_Data\Farewell\Core'
    $stagePlugins = Join-Path $stage 'rwby-ge_Data\Plugins'
    New-Item -ItemType Directory -Path $stageCore, $stagePlugins -Force | Out-Null
    Copy-Item -Path $doorstopX86 -Destination (Join-Path $stage 'winhttp.dll') -Force
    [System.IO.File]::WriteAllText((Join-Path $stage 'doorstop_config.ini'), $doorstopIni, (New-Object System.Text.UTF8Encoding($false)))
    Get-ChildItem -Path $depsCore -Filter '*.dll' | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $stageCore $_.Name) -Force
    }
    foreach ($asset in $requiredCore) {
        Copy-Item -Path (Join-Path $pacoteDir $asset) -Destination (Join-Path $stageCore $asset) -Force
    }
    foreach ($asset in $pluginAssets) {
        $srcAsset = Join-Path $pacoteDir $asset
        if (Test-Path $srcAsset) {
            Copy-Item -Path $srcAsset -Destination (Join-Path $stagePlugins $asset) -Force
        }
    }
    $noticesSrc = Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.md'
    if (Test-Path $noticesSrc) {
        Copy-Item -Path $noticesSrc -Destination (Join-Path $stage 'THIRD-PARTY-NOTICES.md') -Force
    }
    else {
        Write-Warning "THIRD-PARTY-NOTICES.md nao encontrado na raiz do repositorio. O zip ficou sem os avisos de licenca de terceiros. Nao distribua esse zip assim."
    }
    $licensesSrc = Join-Path $PSScriptRoot 'licenses'
    if (Test-Path $licensesSrc) {
        Copy-Item -Path $licensesSrc -Destination (Join-Path $stage 'licenses') -Recurse -Force
    }
    else {
        Write-Warning "Pasta licenses nao encontrada na raiz do repositorio. O zip ficou sem os textos originais das licencas. Nao distribua esse zip assim."
    }
    $zipPath = Join-Path $pacoteDir 'Farewell_M1_1Zip.zip'
    if (Test-Path $zipPath) { Remove-Item -Path $zipPath -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath)
    Write-Host "[6/6] Pacote 1-Zip gerado: $zipPath ($((Get-Item $zipPath).Length) bytes)"
}
finally {
    if (Test-Path $stage) { Remove-Item -Path $stage -Recurse -Force }
}

Write-Host "Depois de abrir o jogo, confira rwby-ge_Data\Farewell\farewell_bootstrap.log e rwby-ge_Data\output_log.txt."
