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

## O que não é distribuído aqui

- RWBY: Grimm Eclipse e os arquivos do jogo pertencem aos seus donos. Nenhum arquivo do jogo, da Unity ou da Steam faz parte deste repositório ou do pacote.
- O gvkModAPI (GVK) não é distribuído aqui.
