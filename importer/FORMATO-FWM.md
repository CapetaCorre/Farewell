# Formato .fwm, versão 1

Uma skin é uma pasta com `model.fwm`, as texturas `.dds`, `skin.ini` e `preview.png`. `model_no_weapon.fwm` e `anims.ini` são opcionais. Quem grava é `Core/SkinWriter.cs`; quem lê é `src/SkinPackageFile.cs`.

Tudo é little-endian. `texto` é o do `BinaryWriter`: tamanho em 7 bits por byte e depois UTF-8. As posições já estão no espaço da Unity: metros, Y para cima, frente em +Z e pés em Y = 0. A frente das faces é `(b - a) x (c - a)`.

| Bloco | Campos |
| --- | --- |
| Cabeçalho | `int32` 0x314D5746 ("FWM1"), `int32` versão, `int32` opções (bit 0: tem ossos), `texto` código de sincronia, `texto` programa que gravou |
| Ossos | `int32` quantidade. Cada um: `texto` nome, `byte` tipo (0 corpo, 1 dedo, 2 mola), `int16` pai (-1 na raiz, sempre antes do filho), `float3` início, `float3` fim |
| Texturas | `int32` quantidade. Cada uma: `texto` arquivo, `byte` uso (0 cor, 1 normal, 2 brilho) |
| Materiais | `int32` quantidade. Cada um: `texto` nome, `int16` x 3 textura de cor, normal e brilho (-1 se não há), `float4` cor, `float3` brilho, `byte` modo (0 opaco, 1 recorte, 2 translúcido), `float` corte, `byte` dois lados |
| Partes | `int32` quantidade. Cada uma: `int16` material, `byte` opções (bit 0: tem tangentes), `int32` vértices, `int32` índices, depois os vértices e os índices em `uint16` |

Cada vértice: `float3` posição, `float3` normal, `float2` UV, `float4` tangente se a parte tiver, e `byte4` ossos mais `float4` pesos se o modelo tiver ossos. Uma parte tem no máximo 64.998 vértices.

O código de sincronia são os 16 primeiros dígitos do SHA-256 do modelo original. Dois jogadores que importaram o mesmo arquivo ficam em sincronia mesmo com qualidade de textura ou `anims.ini` diferentes.

As texturas são DDS com todos os mipmaps e lados em potência de dois. A primeira linha do arquivo é a de baixo, como a Unity guarda. Cor opaca e brilho usam DXT1; cor com transparência usa DXT5; normal map usa DXT5nm, com X no alfa e Y no verde.

Material marcado como dois lados já tem o verso na malha, porque os shaders do jogo escondem o verso. Partes fechadas do corpo não recebem o verso.
