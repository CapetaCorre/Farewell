# Farewell: arquitetura de otimização

Documento para outra IA executar. Uma etapa por vez, na ordem, com medição antes e depois. Nada daqui foi implementado ainda.

## Objetivo

Manter a cena principal em 2K (é o que o usuário vê e quer bonito) e tirar trabalho repetido ou invisível.

Meta em 2K na cena de teste: sair de cerca de 9,3 ms por quadro (108 FPS) para 6,5 ms ou menos (150 FPS), sem perda visível. A meta é uma estimativa e precisa ser confirmada na medição.

## Ambiente

- RWBY: Grimm Eclipse, Unity 5.4, x86, D3D11 (DXVK). C# 5 no `csc` do .NET Framework 4.
- PC medido: RX 9060 XT, Ryzen 5 5600GT, tela 1920x1080.
- "2K" aqui é a resolução interna: `RenderResolution=1` desenha em 2560x1440 e reduz para a tela.
- Configuração do usuário: 1440p, reconstrução 3 ("3D + 2x", "Anime4K 2x" no menu nativo), AO modo 4 (SSGI), sombras 300 m / 4 cascatas / VeryHigh, motor no Ultra+.

## O que foi medido (30/12/2026)

Trailer Vermelho com neve, cena congelada no modo foto, 1,8 s por opção, mudando uma opção de cada vez. Tempo de quadro mediano em ms. A cena A olha para o chão. A cena B tem um Beowolf ocupando boa parte da tela.

| Opção | A | B | Economia A / B |
|---|---|---|---|
| Base (configuração do usuário) | 9,3 | 8,3 | |
| Resolução nativa (1080p) | 5,9 | 5,2 | 3,4 / 3,1 |
| 1620p | 11,4 | 10,2 | custa mais 2,1 / 1,9 |
| Reconstrução 0 (CAS) | 6,0 | 5,0 | 3,3 / 3,3 |
| Reconstrução 1 (Direcional) | 6,0 | 5,0 | 3,3 / 3,3 |
| Reconstrução 2 (Temporal 3D, sem 2x) | 8,1 | 7,1 | 1,2 / 1,2 |
| Sem AO/GI | 8,2 | 7,4 | 1,1 / 0,8 |
| AO modo 1 (SSAO) | 8,4 | 7,7 | 0,9 / 0,6 |
| Sem neve | 8,6 | 7,9 | 0,7 / 0,4 |
| Sombras 150 m / 2 cascatas / High | 8,7 | 7,7 | 0,6 / 0,6 |
| Sem SSR | 9,3 | 8,1 | 0 / 0,15 |
| Sem partículas | 9,3 | 8,1 | 0 / 0,15 |
| Sem contato, god rays ou bloom (cada) | 9,3 | 8,3 | menos de 0,1 |
| Motor no padrão (LOD, árvores, grama, luzes) | 9,3 | 8,3 | 0 |
| Visual do mod desligado, 1440p | 3,1 | 2,8 | 6,2 / 5,5 |
| Visual do mod desligado, 1080p | 3,1 | 3,1 | |

### Leitura

1. **Desenhar a cena em 2K custa pouco.** Com o visual do mod desligado, 1440p e 1080p dão o mesmo tempo. O peso está nos passes do mod, que rodam por pixel em 2560x1440. A GPU estava a 96%.
2. **A reconstrução é o maior custo: 3,3 ms, mais de um terço do quadro.** São duas partes: as quatro camadas da rede 2x (cerca de 1,2 ms) e o `CSResolve` temporal (cerca de 2,1 ms).
3. **Esse trabalho é em boa parte repetido.** A cena sai em 1440p, a rede estima detalhes de 5120x2880, o shader faz a média de volta para 1440p e a `RenderScale` reduz para 1080p.
4. **Partículas não apareceram como problema**, mas a cena estava congelada e sem golpes. Falta medir em combate.
5. O F8 em partida marcou 102 FPS de média e 39 FPS no 1% pior, com 2 coletas de lixo em 8 s. São engasgos de CPU, separados do custo de GPU.

### Limites dos números

É tempo de quadro inteiro, não por passe. São duas vistas de um mapa, com neve e sem combate. Diferença abaixo de 0,1 ms é ruído. As economias não se somam com exatidão.

## Atalho sem código

Trocar "Reconstrução" para **Direcional**, mantendo 2K: de 9,3 para 6,0 ms (108 para 167 FPS) na cena A. Falta comparar a imagem em movimento, porque o modo 1 não tem o antisserrilhado temporal.

## Mapa do código

| Arquivo | Papel |
|---|---|
| `pacote/Farewell.hlsl` | Todos os shaders. `PSWorldLighting` (AO, SSGI, sombras, SSR, neve), `CSA0..3` e `CSResolve` (reconstrução), bloom, `PSComposite` |
| `src/ShaderBridge.cs` | Recursos D3D11 e ordem dos passes em `OnRenderEvent` |
| `src/Temporal.cs` | Rede 2x e histórico (`CreateTemporal`, `ComputeTemporal`) |
| `src/RenderScale.cs` | Câmera em 1440p+ e redução final para a tela |
| `src/Visual.cs` | `LuzPostFX`: parâmetros, clima, partículas, sombras |
| `src/SnowTrail.cs` | Máscara de personagens e mapa de pegadas |
| `src/Config.cs`, `Menu.cs`, `NativeGraphicsMenu.cs` | Opções e os dois menus |

Ordem atual: cena → `PSWorldLighting` (inteira) → rede 2x e `CSResolve` (inteira) → bloom (1/4) → `PSComposite` (inteira) → redução para a tela. O HUD já é desenhado na resolução da tela.

## Resolução alvo de cada parte

| Parte | Hoje | Alvo |
|---|---|---|
| Geometria, texturas, personagens, contornos | 1440p | 1440p, não mexer |
| Luz direta, cor, composição | 1440p | 1440p |
| AO e SSGI | 1440p | 720p, com ampliação guiada por profundidade e normal |
| Luz borrada da neve (`SnowLight`) | 9 leituras por pixel em 1440p | ler de uma cópia da cena em 1/4 |
| Relevo, brilho e pegadas da neve | 1440p | 1440p, só nos pixels com neve |
| Rede 2x | 1440p | desligada quando a cena já passa da resolução da tela |
| `CSResolve` temporal | 1440p | versão leve, ou na resolução da tela |
| Bloom | 1/4 | manter |
| Partículas | 1440p | só mexer se a medição em combate justificar |

## Etapas

### 0. Medição repetível

- `tools/AutoBench.cs` é o medidor usado aqui. Para ligar, numa cópia do projeto fora do repositório: pôr o arquivo em `src/`, adicionar `gameObject.AddComponent<AutoBench>().C = cfg;` no início de `Luz.Awake` e trocar em `Visual.UpdateWeather` a linha `if (snowing && dt <= 0f) currentSnow = 1f;` por `if (snowing) currentSnow = AutoBench.NoSnow ? 0f : 1f;`.
- Abrir o modo foto e apertar Page Down. O resultado sai em `rwby-ge_Data/autobench.csv` em cerca de 75 s. As opções supõem a configuração listada em Ambiente.
- Acrescentar tempo por passe com consultas `D3D11_QUERY_TIMESTAMP` em `ShaderBridge`, lidas alguns quadros depois, sem travar a GPU.
- Medir também: um mapa sem neve, chuva, e combate com muitos golpes (F8, três vezes).

**Pronto quando:** a base repetida varia menos de 2% e há tempo por passe.

### 1. Reconstrução sem trabalho repetido (maior ganho)

- Se a altura interna for pelo menos 1,25x a da tela, não rodar `CSA0..3`. A escolha 3 do usuário passa a valer como modo 2 nesse caso, com aviso no menu.
- Criar um `CSResolveLite`: reprojeção, limite pela vizinhança 3x3 e mistura com o histórico, sem as convoluções de 8 filtros por 16 canais.
- Testar depois o resolve na resolução da tela, lendo a cena em 1440p. Isso funde a redução da `RenderScale` com o temporal e corta 44% dos pixels desse passe.
- Em resolução nativa, manter a rede como está.

**Estimativa:** 2 a 2,8 ms. **Pronto quando:** não há rastro novo em personagem correndo nem serrilhado pior que o do modo 3 em 1440p.

### 2. AO e SSGI em meia resolução

- Separar `ComputeOcclusionAndGI` num passe próprio, em 1280x720, com saída RGBA16F (GI em rgb, AO em a).
- Ampliar em `PSWorldLighting` com 4 amostras pesadas por profundidade e normal.
- Manter o raio em pixels da tela cheia, para o visual não mudar de tamanho.

**Estimativa:** 0,5 a 0,8 ms. **Pronto quando:** não há halo claro em volta de personagens nem cintilação na grama.

### 3. Neve mais barata

- Sair cedo de `ApplySnow` em céu, paredes, personagens e pontos sem cobertura, antes de `SnowLight` e do relevo.
- Trocar as 9 leituras de `SnowLight` por 1 ou 2 numa cópia da luminância em 1/4.
- Perder o grão fino e os brilhos com a distância.
- `SnowTrail`: enviar a textura de pegadas só quando ela mudar.

**Estimativa:** 0,2 a 0,4 ms. **Pronto quando:** a imagem bate com `registro/neve-2.0.0/5-nova-partida-dia.jpg` a olho.

### 4. Sombras

- Testar 200 m com 4 cascatas e resolução VeryHigh. Reduzir a distância antes da resolução.
- Se a sombra distante sumir de forma visível, manter 300 m e testar High.

**Estimativa:** 0,2 a 0,5 ms. **Pronto quando:** a sombra perto da personagem fica igual.

### 5. Engasgos de CPU

- Achar o que aloca memória em partida. Suspeitos para conferir, não confirmados: buscas com `FindObjectsOfType` e `GetComponentsInChildren`, `sharedMaterials` (devolve um array novo a cada chamada, e `SnowTrail.DrawParts` usa todo quadro), textos do HUD e o buffer do replay.
- Guardar os resultados em cache e invalidar na troca de cena, personagem ou skin.

**Pronto quando:** o 1% pior em combate passa de 60 FPS. O valor é uma meta, não uma previsão.

### 6. Partículas, só se a etapa 0 mostrar custo

- Critério: mais de 0,5 ms em combate.
- Uma segunda câmera desenha só as partículas grandes e transparentes (névoa, fumaça, chuva) em meia resolução, com a profundidade reduzida, e compõe com ampliação guiada por profundidade.
- Golpes, rastros de arma e flocos perto da câmera ficam em 1440p.
- Risco: a Unity 5.4 não tem isso pronto, e uma câmera extra também custa CPU.

### 7. Opção no menu

- "Qualidade em 2K": Máxima (como hoje), Equilibrada (etapas 1 a 4) e Leve (equilibrada com reconstrução 1 e SSAO).
- Equilibrada só vira padrão com o ok do usuário.

## Não gastar tempo com

Bloom, god rays, sombras de contato, LOD, distância de árvores e grama: nenhum deu ganho mensurável aqui.

## Regras

- Um commit por etapa, com a tabela de antes e depois. Commit e push só com autorização do usuário.
- Mudou `ShaderParams`? Mudar junto o `cbuffer` do HLSL. São 96 floats, 384 bytes.
- No `OnRenderImage` do D3D11 a linha 0 da textura é a base da imagem. Já causou erro de reprojeção.
- Todo recurso D3D11 novo precisa ser liberado em `Dispose` e no redimensionamento. O processo é de 32 bits e a memória é curta.
- Antes do jogo, rodar o teste da ponte (`tools/Smoke.cs`, comando em `tools/verify_neural.py`). Ele tem que terminar com `Device references: 0`.
- Fechar o jogo do usuário só depois de perguntar.
- Conferir sempre: dia, noite, chuva, neve, modo foto, F4 duas vezes, F9, dupla local em dois monitores e troca de resolução com o jogo aberto.
