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

$managedDir = Join-Path $Game 'rwby-ge_Data\Managed'
$pluginsDir = Join-Path $Game 'rwby-ge_Data\Plugins'
$cleanAsm   = Join-Path $Game 'backup\Managed\Assembly-CSharp.dll'
$gvkBakDir  = Join-Path $Game 'backup\GVK_Legacy'

if (!(Test-Path $cleanAsm)) {
    throw "Base limpa nao encontrada em: $cleanAsm"
}

$cleanHash = (Get-FileHash -Path $cleanAsm -Algorithm SHA256).Hash
if ($cleanHash -ne $ExpectedCleanSha256) {
    throw "SHA-256 de backup\Managed\Assembly-CSharp.dll invalido! Esperado=$ExpectedCleanSha256 Obtido=$cleanHash"
}
Write-Host "[1/5] Base limpa validada (SHA-256: $cleanHash)"

# 2. Move arquivos legados do GVK para backup\GVK_Legacy\ (sem apagar nada!)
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
Write-Host "[2/5] Limpeza de arquivos GVK em Managed\ concluida (preservados em backup\GVK_Legacy\)."

# 3. Compila FarewellLoader.dll + farewell.dll via build.ps1
& powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'build.ps1') -Game $Game
if ($LASTEXITCODE -ne 0) {
    throw 'build.ps1 falhou!'
}
Write-Host "[3/5] Compilacao de FarewellLoader.dll e farewell.dll concluida (exit 0)."

# 4. Copia FarewellLoader.dll para Managed\ e aplica Patch IL cirurgico (+5 bytes) na base limpa
$pacoteDir = Join-Path $PSScriptRoot 'pacote'
$loaderPkg = Join-Path $pacoteDir 'FarewellLoader.dll'
$loaderDst = Join-Path $managedDir 'FarewellLoader.dll'
Copy-Item -Path $loaderPkg -Destination $loaderDst -Force

$cecilCandidates = @(
    'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\Extensions\TestPlatform\Extensions\Mono.Cecil.dll',
    'C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\Extensions\TestPlatform\Extensions\Mono.Cecil.dll'
)
$cecilPath = $cecilCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (!$cecilPath) {
    throw 'Mono.Cecil.dll nao encontrado para o patch IL.'
}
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

# Remove LuzDaDuplaPlugin_description.txt / LuzDaDupla.hlsl antigos se presentes? Nao apaga nada, apenas garante estrutura Farewell
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Mods') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Accessories') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Skins') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Photos') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $Game 'rwby-ge_Data\Farewell\Textures') -Force | Out-Null

Write-Host "[5/5] FarewellLoader + Farewell Core instalados com sucesso na base limpa!"
