# Fluxo de Skins com Blender (`LuzDaDupla`)

A aba **Skins** no menu do mod (`Insert` -> **Skins**) carrega pacotes instalados em:
`D:\SteamLibrary\steamapps\common\RWBY_GE\rwby-ge_Data\LuzDaDupla\Skins\<NomeDaSkin>\`

Todos os scripts em `blender/` são parametrizados via linha de comando e **exportam sempre para uma pasta separada de prévia** (`blender\_preview\<NomeDaSkin>\`) por padrão, preservando seus `.glb`, `.blend` e skins já instaladas no jogo.

---

## 1. Estrutura de um Pacote de Skin

Cada pasta em `LuzDaDupla\Skins\<NomeDaSkin>\` pode conter:

| Arquivo | Obrigatório? | Descrição |
| --- | --- | --- |
| `skin.png` | Sim (3D) / Opcional (Textura) | Textura principal (albedo/diffuse). Em skins apenas de textura, você também pode usar o nome do material exportado pelo template (ex: `Ruby_Body.png`). |
| `normal.png` / `emission.png` | Opcional | Mapa normal (`_BumpMap`) e mapa emissivo (`_EmissionMap`). |
| `tint.txt` | Opcional | Cor multiplicadora em hex (`#FF2244`) ou RGB (`255,34,68`). |
| `preview.png` | Recomendado | Miniatura `96x96` exibida na lista da aba **Skins** (gerada automaticamente pelo `import_glb_skin.py`). |
| `skin.ini` | Recomendado | Manifesto com metadados (`name`, `character`, `mode`, `hideWeapon`, `scale`, `author`, `notes`). |
| `model.obj` | Só para Modelo 3D | Malha 3D triangulada nas coordenadas do Unity (deduplicada automaticamente pelo `SkinManager`). |
| `weights.txt` + `bones.txt` | Só para Modelo 3D articulado | Até 4 pesos normalizados por vértice + hierarquia em pose de descanso dos 19 ossos humanoides. Omitidos em `mode=static`. |

Exemplo de `skin.ini`:
```ini
name=Tung Tung Tung Sahur
character=Any
mode=skinned
hideWeapon=false
scale=1.0000
author=LuzDaDupla
notes=Compatível com todos os 8 personagens via retargeting de 19 ossos
```

---

## 2. Converter Modelos 3D (`.glb`, `.fbx`, `.obj`, `.blend`) com `import_glb_skin.py`

O script `import_glb_skin.py` roda via Blender CLI (testado no Blender 4.x / 5.3) e cobre 4 cenários:

### A) GLB/FBX/BLEND humanoide já rigado (`--mode rigged` ou `--mode auto`)
Detecta automaticamente ossos Mixamo, VRM/VRoid, Unity Humanoid, Rigify, Biped ou RWBY, acumula pesos de ossos filhos (dedos -> mão, cabelo/mandíbula -> cabeça, twist -> braço/antebraço) nos **19 ossos canônicos do jogo**, normaliza altura/pivô/orientação e exporta para `_preview`:

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe" -b --python "D:\RWBY mods\blender\import_glb_skin.py" -- `
    --input "D:\MeusModelos\personagem_mixamo.glb" `
    --name "MinhaSkin_Rigged" `
    --character Weiss `
    --mode rigged `
    --dump-bone-map "D:\RWBY mods\blender\_preview\MinhaSkin_Rigged\bone_map.json"
```
> Se o modelo tiver nomes de ossos fora do padrão, edite o `bone_map.json` gerado (`"l hand": "NomeDoOssoDaMao"`, etc.) e rode novamente passando `--bone-map "...\bone_map.json"`.

### B) Humanoide sem esqueleto (`--mode unrigged`)
Centraliza X/Y, apoia os pés em `Z=0`, ajusta a altura para a personagem alvo (`Ruby=1.54m`, `Weiss=1.60m`, `Blake=1.66m`, `Yang=1.72m`, `Jaune=1.82m`, `Nora=1.56m`, `Pyrrha=1.75m`, `Ren=1.74m`, ou `--height <metros>`) e gera pesos automáticos limpos nos 19 ossos:

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe" -b --python "D:\RWBY mods\blender\import_glb_skin.py" -- `
    --input "D:\RWBY mods\blender\tung_tung_tung_sahur.glb" `
    --name "Tung_AutoRig" `
    --character Ruby `
    --mode unrigged
```

### C) Mascotes, acessórios ou objetos rígidos presos a um osso (`--mode rigid --attach-bone <Osso>`)
Mantém o objeto 100% rígido (sem deformação elástica) acompanhando um osso específico como `Head`, `Pelvis`, `Spine1`, `L Hand` ou `R Hand`:

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe" -b --python "D:\RWBY mods\blender\import_glb_skin.py" -- `
    --input "D:\MeusModelos\mascote.glb" `
    --name "Mascote_Cabeca" `
    --character Yang `
    --mode rigid `
    --attach-bone Head `
    --height 0.45
```

### D) Objeto estático puro (`--mode rigid` sem `--attach-bone`)
Gera `model.obj` + `skin.ini` com `mode=static` (sem `weights.txt` nem `bones.txt`), renderizado via `MeshFilter`/`MeshRenderer` na raiz da personagem:

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe" -b --python "D:\RWBY mods\blender\import_glb_skin.py" -- `
    --input "D:\MeusModelos\estatua.glb" `
    --name "Estatua_Teste" `
    --mode rigid
```

### Publicando no Jogo após Conferir a Prévia
Depois de conferir `report.json` e os arquivos em `blender\_preview\<NomeDaSkin>\`, adicione `--publish-dir` (ou copie a pasta manualmente) para instalar em `LuzDaDupla\Skins\`:

```powershell
--publish-dir "D:\SteamLibrary\steamapps\common\RWBY_GE\rwby-ge_Data\LuzDaDupla\Skins\MinhaSkin"
```
No jogo, abra `Insert` -> aba **Skins** -> **Recarregar Lista**. As armas originais são preservadas por padrão (use **Ocultar Arma Original** no menu ou `--hide-weapon` na exportação quando a skin já trouxer arma própria).

---

## 3. Inspecionar Esqueleto e Animações Reais no Blender (`import_weiss_anim.py`)

Para montar uma cena de referência no Blender com o esqueleto real de qualquer um dos **8 personagens** (`Ruby`, `Weiss`, `Blake`, `Yang`, `Jaune`, `Nora`, `Pyrrha`, `Ren`) e testar uma animação `.anim` exportada:

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.3\blender.exe" -b --python "D:\RWBY mods\blender\import_weiss_anim.py" -- `
    --character Jaune `
    --anim "D:\RWBY mods\blender\export\anim\ExportedProject\Assets\AnimationClip\Idle_10.anim" `
    --out-blend "D:\RWBY mods\blender\_preview\jaune_idle_preview.blend"
```

---

## 4. Skins Rápidas de Textura (Repaint / Re-skin sem trocar malha)
1. Entre em uma partida com o personagem desejado.
2. Aperte `Insert` -> aba **Skins** -> **Exportar Template** (gera `Skins\_Template_<Personagem>\*.png`).
3. Pinte as texturas no Blender / Krita / Photoshop e salve em `Skins\<SuaSkin>\` mantendo os nomes dos materiais (ou `skin.png`) + um `skin.ini` opcional com `character=<Personagem>`.
