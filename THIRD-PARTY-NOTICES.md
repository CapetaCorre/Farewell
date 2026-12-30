# Componentes de terceiros usados pelo Farewell

Este arquivo lista o que o Farewell usa e distribui de outros projetos. As versões foram conferidas nos binários do repositório. As licenças foram conferidas na página de cada projeto no GitHub em 29/12/2026.

Pendência antes de publicar uma release: copiar os arquivos LICENSE originais de cada projeto para uma pasta `licenses\` do pacote. Este arquivo é só um resumo e não substitui os textos originais das licenças.

## Unity Doorstop 4.4.0 (NeighTools)

- O que entra no pacote: `winhttp.dll` (x86) na raiz do jogo. O repositório também guarda a versão x64 em `deps\doorstop\x64`, que o instalador não usa.
- Licença: LGPL-2.1.
- Origem: https://github.com/NeighTools/UnityDoorstop
- O binário é distribuído sem modificação. Você pode trocar o `winhttp.dll` por outra compilação da mesma versão do Doorstop, tirada do projeto original.

## HarmonyX 2.13.0 (BepInEx)

- O que entra no pacote: `0Harmony.dll` em `rwby-ge_Data\Farewell\Core\`.
- Licença: MIT. O HarmonyX é um fork do Harmony 2 (https://github.com/pardeike/Harmony), também MIT.
- Origem: https://github.com/BepInEx/HarmonyX

## MonoMod

- O que entra no pacote, em `rwby-ge_Data\Farewell\Core\`: `MonoMod.RuntimeDetour.dll` 25.1.2, `MonoMod.Utils.dll` 25.0.6, `MonoMod.Core.dll` 1.1.2, `MonoMod.Backports.dll` 1.1.2, `MonoMod.ILHelpers.dll` 1.1.0 e `MonoMod.Iced.dll` 1.17.0.
- Licença: MIT.
- Origem: https://github.com/MonoMod/MonoMod
- Pelo nome, o `MonoMod.Iced.dll` é um reempacotamento do iced (https://github.com/icedland/iced), que é MIT. Não confirmado: a página do MonoMod não fala do Iced, então essa relação precisa ser conferida no projeto original.

## Mono.Cecil 0.10.4

- O que entra no pacote, em `rwby-ge_Data\Farewell\Core\`: `Mono.Cecil.dll`, `Mono.Cecil.Mdb.dll`, `Mono.Cecil.Pdb.dll` e `Mono.Cecil.Rocks.dll`.
- Licença: MIT.
- Origem: https://github.com/jbevain/cecil

## Anime4K (bloc97)

- O que entra no pacote: o `Farewell.hlsl` traz uma adaptação do shader Anime4K Upscale CNN x2 S, usada pelo modo 3 de reconstrução.
- Licença: MIT.
- Origem: https://github.com/bloc97/Anime4K

## Real-ESRGAN (xinntao)

- O que entra no pacote: nada. Os pesos `realesr-animevideov3` são baixados e usados só por um script local do autor (`tools/upscale_textures_ai.py`, fora do repositório) para gerar texturas DDS.
- Licença do repositório: BSD-3-Clause.
- Origem: https://github.com/xinntao/Real-ESRGAN
- Não confirmado: a página do projeto não traz uma licença separada para os arquivos de pesos. Aqui eles são tratados como cobertos pela BSD-3-Clause do repositório, mas isso precisa ser conferido antes de distribuir os pesos ou texturas geradas com eles.

## Farewell Importer

O `FarewellImporter.exe` é um programa separado e leva estes componentes. As licenças foram conferidas em 30/12/2026.

- .NET 10 e Windows Forms (Microsoft): MIT. https://github.com/dotnet/runtime
- SharpGLTF 1.0.7: MIT. https://github.com/vpenades/SharpGLTF
- BCnEncoder.Net 2.3.0: MIT ou Unlicense. https://github.com/Nominom/BCnEncoder.NET
- StbImageSharp 2.30.16 e StbImageWriteSharp 1.16.7: domínio público (Unlicense) ou MIT no primeiro, domínio público no segundo. https://github.com/StbSharp
- CommunityToolkit.HighPerformance 8.4: MIT. https://github.com/CommunityToolkit/dotnet
- ufbx 0.25.0: MIT ou domínio público. Fonte e licença em `importer/native/third_party/ufbx`. https://github.com/ufbx/ufbx
- meshoptimizer 1.0: MIT. Fonte e licença em `importer/native/third_party/meshoptimizer`. https://github.com/zeux/meshoptimizer
- MikkTSpace: zlib, no início do próprio código-fonte em `importer/native/third_party/mikktspace`. https://github.com/mmikk/MikkTSpace

## Modelos 3D das skins no pacote

Vão em `rwby-ge_Data\Farewell\Skins\`. Foram convertidos pelo Farewell Importer: malha adaptada ao esqueleto do jogo, texturas em DXT e, no Sahur, a arma separada do corpo. Autor e licença são os gravados no arquivo original.

- Labubu: "Labubu & Red bull 3D", de Alex CGW (https://sketchfab.com/alex.cgwarrior). CC BY-NC 4.0, sem uso comercial (https://creativecommons.org/licenses/by-nc/4.0/). https://sketchfab.com/3d-models/labubu-red-bull-3d-2e8fefae2fc64ea488f9590d01e55d48
- Riven: "Riven", de schurles (https://sketchfab.com/schurles). CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/). https://sketchfab.com/3d-models/riven-adae06ba4b7a4cbeab892957bc40331b
- Sahur: "Tung Tung Tung Sahur", de Eks.Art (https://sketchfab.com/Eks.Art). CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/). https://sketchfab.com/3d-models/tung-tung-tung-sahur-91ddd9079bd84019ba4a12e01d93a0d6

Personagens e marcas são dos respectivos donos, que não têm ligação com o Farewell.

## O que não é distribuído aqui

- RWBY: Grimm Eclipse e os arquivos do jogo pertencem aos seus donos. Nenhum arquivo do jogo, da Unity ou da Steam faz parte deste repositório ou do pacote.
- O gvkModAPI (GVK) não é distribuído aqui.
