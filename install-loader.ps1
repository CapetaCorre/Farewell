param(
    [string]$Game = 'D:\SteamLibrary\steamapps\common\RWBY_GE'
)
$ErrorActionPreference = 'Stop'
$ExpectedCleanSha256 = '3939DA8A453D2C99DBD329AC4F371CBA82338FA427DF0EBAAB13233F2713EEB2'
$ExpectedGvkSha256   = '39C0AF373499E12356C32CCE649E20EB538CFC5010905DAF05BC22655D2FBD53'

# 1. Verifica se rwby-ge.exe esta fechado
$running = Get-Process -Name 'rwby-ge' -ErrorAction SilentlyContinue
if ($running) {
    throw 'Feche o jogo (rwby-ge.exe) antes de executar install-loader.ps1!'
}

Write-Warning "install-loader.ps1 e o caminho LEGADO (patch IL em Assembly-CSharp.dll). O caminho atual e install-m1.ps1 (Doorstop, sem patch)."
Write-Warning "Este script copia apenas FarewellLoader.dll para Managed\. 0Harmony.dll e MonoMod ficam em Farewell\Core\ e so sao carregados pelo bootstrap do install-m1.ps1. Sem eles o menu MODS nativo pode nao abrir."
if ((Test-Path (Join-Path $Game 'winhttp.dll')) -and (Test-Path (Join-Path $Game 'doorstop_config.ini'))) {
    Write-Warning "Doorstop detectado na raiz do jogo (instalacao M1). Rodar este script por cima deixa duas copias de FarewellLoader.dll (Managed\ e Farewell\Core\) e a de Managed\ pode passar a valer. Para voltar ao M1, rode install-m1.ps1 de novo."
}

$managedDir = Join-Path $Game 'rwby-ge_Data\Managed'
$pluginsDir = Join-Path $Game 'rwby-ge_Data\Plugins'
$cleanAsm   = Join-Path $Game 'backup\Managed\Assembly-CSharp.dll'
$gvkBakDir  = Join-Path $Game 'backup\GVK_Legacy'
$pacoteDir  = Join-Path $PSScriptRoot 'pacote'

if (!(Test-Path $managedDir)) {
    throw "Pasta do jogo invalida: $Game (use -Game 'C:\caminho\RWBY_GE')"
}
if (!(Test-Path $cleanAsm)) {
    throw "Base limpa nao encontrada em: $cleanAsm"
}

$cleanHash = (Get-FileHash -Path $cleanAsm -Algorithm SHA256).Hash
if ($cleanHash -ne $ExpectedCleanSha256) {
    throw "SHA-256 de backup\Managed\Assembly-CSharp.dll invalido! Esperado=$ExpectedCleanSha256 Obtido=$cleanHash"
}
Write-Host "[1/5] Base limpa validada (SHA-256: $cleanHash)"

# Procura o Mono.Cecil antes de mexer no jogo. A copia do repositorio e a ultima opcao.
$cecilCandidates = @(
    'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\Extensions\TestPlatform\Extensions\Mono.Cecil.dll',
    'C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\Extensions\TestPlatform\Extensions\Mono.Cecil.dll',
    (Join-Path $PSScriptRoot 'deps\Core\Mono.Cecil.dll')
)
$cecilPath = $cecilCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (!$cecilPath) {
    throw 'Mono.Cecil.dll nao encontrado para o patch IL.'
}

# 2. Compila FarewellLoader.dll + farewell.dll via build.ps1 (antes de mexer no jogo)
& powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'build.ps1') -Game $Game
if ($LASTEXITCODE -ne 0) {
    throw 'build.ps1 falhou! Nada foi alterado na pasta do jogo.'
}
$requiredAssets = @('farewell.dll', 'Farewell.hlsl')
$optionalAssets = @(
    'FarewellNeural.bin',
    'farewell_description.txt',
    'Farewell.png',
    'Farewell-Weiss.png',
    'Farewell-Blake.png',
    'Farewell-Yang.png'
)
foreach ($asset in (@('FarewellLoader.dll') + $requiredAssets)) {
    $srcAsset = Join-Path $pacoteDir $asset
    if (!(Test-Path $srcAsset)) {
        throw "Arquivo obrigatorio ausente na pasta pacote: $asset (nada foi alterado na pasta do jogo)"
    }
}
Write-Host "[2/5] Compilacao de FarewellLoader.dll e farewell.dll concluida (exit 0) e arquivos obrigatorios conferidos."

# 3. Move arquivos legados do GVK para backup\GVK_Legacy\ (sem apagar nada!)
New-Item -ItemType Directory -Path $gvkBakDir -Force | Out-Null

$liveAsm = Join-Path $managedDir 'Assembly-CSharp.dll'
if (Test-Path $liveAsm) {
    $liveHash = (Get-FileHash -Path $liveAsm -Algorithm SHA256).Hash
    if ($liveHash -eq $ExpectedGvkSha256) {
        $dstGvkAsm = Join-Path $gvkBakDir 'Assembly-CSharp.dll'
        if (!(Test-Path $dstGvkAsm)) {
            Move-Item -Path $liveAsm -Destination $dstGvkAsm -Force
            Write-Host "  Movido Assembly-CSharp.dll (GVK) -> backup\GVK_Legacy\"
        }
    }
}

$gvkFiles = @(
    'gvkModHook.dll',
    'gvkModAPI.dll',
    'gvkMissionsMod.dll',
    'gvkmissionsmod',
    'rwbyBotAI.dll',
    'SplitScreenMod.dll',
    'StartGameChange.vbs',
    'cmdlist.txt',
    'CommandHelp.txt',
    'modsdata',
    'mission_board_by_jestereir.image',
    'vrmat',
    'qrowvoice'
)

foreach ($gf in $gvkFiles) {
    $srcPath = Join-Path $managedDir $gf
    if (Test-Path $srcPath) {
        $dstPath = Join-Path $gvkBakDir $gf
        if (Test-Path $dstPath) {
            $dstPath = Join-Path $gvkBakDir ($gf + '.bak_' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
        }
        Move-Item -Path $srcPath -Destination $dstPath -Force
        Write-Host "  Movido GVK residual: $gf -> backup\GVK_Legacy\"
    }
}
Write-Host "[3/5] Limpeza de arquivos GVK em Managed\ concluida (preservados em backup\GVK_Legacy\)."

# 4. Copia FarewellLoader.dll para Managed\ e aplica Patch IL cirurgico (+5 bytes) na base limpa
# Se o Assembly-CSharp.dll atual nao for nem a base limpa nem o do GVK, guarda uma copia antes de trocar.
# O nome usa o comeco do SHA-256, entao reinstalar nao acumula copias iguais.
if (Test-Path $liveAsm) {
    $liveNowHash = (Get-FileHash -Path $liveAsm -Algorithm SHA256).Hash
    if (($liveNowHash -ne $ExpectedCleanSha256) -and ($liveNowHash -ne $ExpectedGvkSha256)) {
        $unknownBak = Join-Path (Join-Path $Game 'backup') ('Assembly-CSharp.antes_do_farewell_' + $liveNowHash.Substring(0, 12) + '.dll')
        if (!(Test-Path $unknownBak)) {
            Copy-Item -Path $liveAsm -Destination $unknownBak
            Write-Host "  Assembly-CSharp.dll atual (SHA-256 $liveNowHash) copiado para: $unknownBak"
        }
    }
}
$loaderPkg = Join-Path $pacoteDir 'FarewellLoader.dll'
$loaderDst = Join-Path $managedDir 'FarewellLoader.dll'
Copy-Item -Path $loaderPkg -Destination $loaderDst -Force

Add-Type -Path $cecilPath

$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
$resolver.AddSearchDirectory($managedDir)
$resolver.AddSearchDirectory((Split-Path $cleanAsm))
$rp = New-Object Mono.Cecil.ReaderParameters
$rp.AssemblyResolver = $resolver

$loaderAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($loaderDst, $rp)
$bootMethod = ($loaderAsm.MainModule.GetType('FarewellLoader').Methods | Where-Object { $_.Name -eq 'Boot' })
if (!$bootMethod) { throw 'Metodo FarewellLoader::Boot() nao encontrado!' }

$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($cleanAsm, $rp)
$awake = ($asm.MainModule.GetType('ApplicationManager').Methods | Where-Object { $_.Name -eq 'Awake' })
if (!$awake) { throw 'Metodo ApplicationManager::Awake() nao encontrado!' }

$origCodeSize = $awake.Body.CodeSize
$bootRef = $asm.MainModule.ImportReference($bootMethod)
$il = $awake.Body.GetILProcessor()
$lastIns = $awake.Body.Instructions[$awake.Body.Instructions.Count - 1]
if ($lastIns.OpCode.Name -ne 'ret') {
    throw "Instrucao final inesperada em ApplicationManager.Awake(): $($lastIns.OpCode.Name)"
}

$callIns = $il.Create([Mono.Cecil.Cil.OpCodes]::Call, $bootRef)
$il.InsertBefore($lastIns, $callIns)

$tmpPatched = Join-Path $managedDir 'Assembly-CSharp.dll.tmp_farewell'
$asm.Write($tmpPatched)
$loaderAsm.Dispose()
$asm.Dispose()

# Troca atomica para Managed\Assembly-CSharp.dll
if (Test-Path $liveAsm) {
    Remove-Item -Path $liveAsm -Force
}
Move-Item -Path $tmpPatched -Destination $liveAsm -Force

$patchedHash = (Get-FileHash -Path $liveAsm -Algorithm SHA256).Hash
$patchedSize = (Get-Item $liveAsm).Length
Write-Host "[4/5] Patch IL cirurgico aplicado em Managed\Assembly-CSharp.dll ($patchedSize bytes | Awake: $origCodeSize -> $($origCodeSize + 5) bytes | SHA-256: $patchedHash)"

# 5. Instala farewell.dll, Farewell.hlsl, FarewellNeural.bin e logos em rwby-ge_Data\Plugins\
New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null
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

# Remove LuzDaDuplaPlugin_description.txt / LuzDaDupla.hlsl antigos se presentes? Nao apaga nada, apenas garante estrutura Farewell
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Mods') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Accessories') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Skins') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Photos') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Textures') -Force | Out-Null

Write-Host "[5/5] FarewellLoader + Farewell Core instalados na base limpa (caminho legado)."
Write-Host "Depois de abrir o jogo, confira rwby-ge_Data\output_log.txt."
