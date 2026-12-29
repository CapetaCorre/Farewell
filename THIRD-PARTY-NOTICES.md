# Componentes de terceiros usados pelo Farewell

Este arquivo lista o que o Farewell usa e distribui de outros projetos. As versões foram conferidas nos binários do repositório. As licenças foram conferidas em 29/12/2026 no código-fonte da versão distribuída e, para HarmonyX, MonoMod e Mono.Cecil, também no pacote oficial do NuGet.

Os textos originais estão na pasta `licenses\`, que acompanha o pacote. Este arquivo é só um resumo e não substitui esses textos. O que ainda não tem licença confirmada está na seção "Pendências de licença".

## Unity Doorstop 4.4.0 (NeighTools)

- O que entra no pacote: `winhttp.dll` (x86) na raiz do jogo. O repositório também guarda a versão x64 em `deps\doorstop\x64`, que o instalador não usa.
- Licença: LGPL-2.1. Texto: `licenses\UnityDoorstop-LICENSE.txt`.
- Origem e código-fonte da versão distribuída: https://github.com/NeighTools/UnityDoorstop/tree/v4.4.0
- O binário é distribuído sem modificação. Você pode trocar o `winhttp.dll` por outra compilação da mesma versão do Doorstop, tirada do projeto original.

## HarmonyX 2.13.0 (BepInEx)

- O que entra no pacote: `0Harmony.dll` em `rwby-ge_Data\Farewell\Core\`.
- Licença: MIT. O HarmonyX é um fork do Harmony 2 (https://github.com/pardeike/Harmony), também MIT. Textos: `licenses\HarmonyX-LICENSE.txt` e `licenses\Harmony-LICENSE.txt`.
- Origem: https://github.com/BepInEx/HarmonyX
- O `0Harmony.dll` inclui código de outros projetos:
  - `TypeNameHelper`, adaptado do Ben.Demystifier (https://github.com/benaadams/Ben.Demystifier), Copyright (c) .NET Foundation, Apache-2.0. Texto: `licenses\Ben.Demystifier-LICENSE.txt`.
  - JetBrains.Annotations, Copyright (c) 2016 JetBrains, MIT. Texto, copiado do cabeçalho do código-fonte: `licenses\JetBrains.Annotations-LICENSE.txt`.

## MonoMod

- O que entra no pacote, em `rwby-ge_Data\Farewell\Core\`: `MonoMod.RuntimeDetour.dll` 25.1.2, `MonoMod.Utils.dll` 25.0.6, `MonoMod.Core.dll` 1.1.2, `MonoMod.Backports.dll` 1.1.2, `MonoMod.ILHelpers.dll` 1.1.0 e `MonoMod.Iced.dll` 1.17.0.
- Licença: MIT. Texto: `licenses\MonoMod-LICENSE.txt`.
- Origem: https://github.com/MonoMod/MonoMod
- O `MonoMod.Iced.dll` é uma compilação do iced (https://github.com/icedland/iced), MIT. Confirmado: o repositório do MonoMod inclui o iced como submódulo, e o pacote oficial MonoMod.Core 1.1.2 traz essa DLL junto com a licença do iced. Texto: `licenses\Iced-LICENSE.txt`.
- O `MonoMod.Backports.dll` e o `MonoMod.ILHelpers.dll` incluem código do .NET, Copyright (c) .NET Foundation and Contributors, MIT. Texto: `licenses\dotnet-LICENSE.txt`.
- O `HashCode` do `MonoMod.Backports.dll` se baseia no xxHash, Copyright (C) 2012-2016 Yann Collet, BSD-2-Clause. Texto, copiado do cabeçalho do código-fonte: `licenses\xxHash-LICENSE.txt`.

## Mono.Cecil 0.10.4

- O que entra no pacote, em `rwby-ge_Data\Farewell\Core\`: `Mono.Cecil.dll`, `Mono.Cecil.Mdb.dll`, `Mono.Cecil.Pdb.dll` e `Mono.Cecil.Rocks.dll`.
- Licença: MIT. Texto: `licenses\Mono.Cecil-LICENSE.txt`.
- Origem: https://github.com/jbevain/cecil
- O `Mono.Cecil.Pdb.dll` inclui o Microsoft.Cci.Pdb, Copyright (c) Microsoft, Microsoft Public License (Ms-PL). Texto: `licenses\Microsoft.Cci.Pdb-LICENSE.txt`.
- O `Mono.Cecil.Pdb.dll` também traz código (C) 2008 Juerg Billeter, com licença MIT/X11 indicada no cabeçalho dos arquivos.
- O `Mono.Cecil.Mdb.dll` inclui o Mono.CompilerServices.SymbolWriter (Ximian, Novell e Xamarin), MIT. Texto, copiado do cabeçalho do código-fonte: `licenses\Mono.CompilerServices.SymbolWriter-LICENSE.txt`.
- O `Mono.Cecil.dll` inclui o `CryptoConvert` do Mono.Security (Motus Technologies e Novell), MIT. Texto, copiado do cabeçalho do código-fonte: `licenses\Mono.Security-LICENSE.txt`.

## Anime4K (bloc97)

- O que entra no pacote: o `Farewell.hlsl` traz uma adaptação do shader Anime4K Upscale CNN x2 S, usada pelo modo 3 de reconstrução. O `FarewellNeural.bin` contém os pesos dessa mesma rede, junto com os pesos treinados para o Farewell.
- Licença: MIT. Texto: `licenses\Anime4K-LICENSE.txt`. O aviso do shader original também está no `Farewell.hlsl`.
- Origem: https://github.com/bloc97/Anime4K

## Real-ESRGAN (xinntao)

- O que entra no pacote: nada. Os pesos `realesr-animevideov3` são baixados e usados só por um script local do autor (`tools/upscale_textures_ai.py`, fora do repositório) para gerar texturas DDS.
- Licença do repositório: BSD-3-Clause. Texto: `licenses\Real-ESRGAN-LICENSE.txt`.
- Origem: https://github.com/xinntao/Real-ESRGAN
- A licença dos arquivos de pesos não está confirmada. Veja "Pendências de licença".

## Pendências de licença

- Pesos `realesr-animevideov3` do Real-ESRGAN: o projeto não declara uma licença própria para os arquivos de pesos. Os pesos não fazem parte do repositório nem do pacote. Confirmar com o autor antes de distribuir os pesos ou texturas geradas com eles.
- Curvas de tonemapping "ACES" e "Uncharted 2" no `Farewell.hlsl`: são fórmulas curtas e conhecidas, sem indicação de origem no código. A origem e a licença não foram confirmadas.

## O que não é distribuído aqui

- RWBY: Grimm Eclipse e os arquivos do jogo pertencem aos seus donos. Nenhum arquivo do jogo, da Unity ou da Steam faz parte deste repositório ou do pacote.
- O gvkModAPI (GVK) não é distribuído aqui.
