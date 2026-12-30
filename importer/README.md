# Farewell Importer

Transforma um modelo 3D baixado pelo jogador em uma skin do Farewell, sem Blender. Encontra os ossos do modelo, ou cria um esqueleto quando não há, e a skin passa a seguir as animações do jogo.

| Formato | Situação |
| --- | --- |
| `.glb`, `.gltf` | Lido pela SharpGLTF |
| `.vrm` 0.x e 1.0 | Lido pela SharpGLTF, usando o mapa de ossos do próprio arquivo |
| `.fbx` binário e ASCII | Lido pela ufbx |
| `.obj` com `.mtl`, `.pmx`, `.stl` | Leitores próprios |
| `.blend` | Não abre. No Blender, exporte para `.glb` |

Malhas comprimidas com Draco ou meshopt e texturas WebP ou KTX2 ainda não são aceitas. Exporte de novo sem compressão.

## Usar

Abra o `FarewellImporter.exe`, arraste o modelo e clique em **Instalar**. No jogo, abra `Insert` > Skins > **Recarregar**. A skin só funciona com um `farewell.dll` que leia `.fwm` (`src/SkinPackageFile.cs`).

Pela linha de comando:

```
FarewellImporter.exe modelo.glb --install --character Ruby --name "Minha skin"
FarewellImporter.exe modelo.glb --out pasta --max-texture 1024 --max-triangles 30000
FarewellImporter.exe modelo.glb --list-materials
FarewellImporter.exe modelo.glb --install --weapon-materials "Espada"
```

Se o modelo já vem segurando uma arma na mesma malha, separe a arma e diga quem pode usá-la. Os outros personagens ficam com a arma deles:

```
FarewellImporter.exe modelo.glb --install --held-weapon --weapon-for Weiss --mirror
```

`--mirror` troca os lados do modelo, útil quando a arma está na mão contrária à do personagem. Essas três opções só existem na linha de comando. No jogo, a arma da skin pode ser escondida em `Insert` > Skins > Visibilidade.

`--help` mostra todas as opções. Ao trocar uma skin, a anterior vai para `Skins\_antigas` e o `anims.ini` dela é mantido.

## Compilar

Precisa do SDK do .NET 10.

```
.\importer\build-importer.ps1
```

O executável sai em `importer\build\publish`. A `farewell_native.dll` já vem pronta em `native\win-x64`; para refazer, rode `native/build.sh` com o mingw-w64.

## Pastas

- `Core`: leitura, ossos, malha, texturas e gravação do pacote.
- `App`: janela para Windows.
- `Cli`: o mesmo conversor sem janela, que também roda no Linux.
- `Tests`: converte modelos e confere o resultado com o leitor do próprio mod.
- `native`: ufbx, MikkTSpace e meshoptimizer, com uma ponte em C++.

O formato do pacote está em [FORMATO-FWM.md](FORMATO-FWM.md).

## Testar no Linux

```
native/build.sh linux /tmp
dotnet build Tests -c Release
cp /tmp/libfarewell_native.so build/bin/FarewellImporter.Tests/Release/net10.0/
build/bin/FarewellImporter.Tests/Release/net10.0/FarewellImporter.Tests
```
