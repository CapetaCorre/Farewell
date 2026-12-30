<p align="center">
  <img src="Marcas/Farewell-Ruby.png" alt="Farewell" width="460">
</p>

# Farewell 2.1

Mod para **RWBY: Grimm Eclipse** com carregador próprio, modos solo e local em 2 monitores, missões extras, aliados Grimm, skins 3D, melhorias gráficas e suporte ao DualSense.

## Carregador próprio e módulos

O Farewell roda pelo `FarewellBootstrap` e `FarewellLoader` via Doorstop, sem alterar o `Assembly-CSharp.dll`. O botão **MODS** (menu principal e ESC) ativa ou configura cada módulo separadamente (Skins, Gráficos, Coop e Solo).

Se uma inicialização falhar antes do menu, o Crash Guard avisa na tela, desativa o plugin suspeito (o próprio Farewell continua ligado, com a opção de Modo Seguro) e registra os logs em `rwby-ge_Data\Farewell\farewell_bootstrap.log` e `rwby-ge_Data\output_log.txt`.

## O que tem na versão 2.1

| Área | Recursos |
| :--- | :--- |
| **2 Jogadores (2 Monitores)** | Abre uma segunda janela no outro monitor em sala privada. Cada jogador escolhe teclado/mouse ou controle (inclusive dois DualSense), com save protegido no jogador 2. |
| **Missões Extras** | Quatro missões em mapas de Horda: *Trailer Vermelho* (com neve), *Limpeza na Floresta*, *Caça a Fantasmas* (Grimm invisíveis) e *Beowolves Mutantes*. Jogável no solo (3 quedas) e na dupla (6 quedas). |
| **Horda Solo** | Horda e Horda Infinita offline pelo botão **HORDA SOLO**, com 5 mapas por modo, onda inicial de 1 a 50 e pulo para as ondas 10, 25 ou 50 pelo menu `Insert`. |
| **Grimm Aliado e Montaria** | `J` recruta ou dispensa o Grimm na mira (até 8) e `K` monta ou desce. No menu `Insert`, invoque aliados e ajuste quantidade, vida, dano, velocidade e tamanho dos Grimm. |
| **Desafio e Câmera** | Modo sem aura, tempo de renascimento, câmera lenta (`L`) e primeira pessoa (`N`). No controle, segure `L3` + direcional (cima monta, esquerda recruta, baixo câmera lenta, direita primeira pessoa). |
| **Skins 3D e Animações** | Esqueleto proxy de 19 ossos nos 8 personagens, pré-cache em RAM, troca com pulso de aura, opção com/sem arma nativa, variações de movimento (`anims.ini`) e Armeiro para armas separadas. |
| **Importador de Modelos** | `FarewellImporter.exe` (Windows x64, baixado à parte) transforma `.glb`, `.gltf`, `.vrm`, `.fbx`, `.obj`, `.pmx` e `.stl` em skin, sem Blender. Detalhes em [importer/README.md](importer/README.md). |
| **Gráficos e Clima** | Menu Liquid Glass (`Insert`) com ciclo dia/noite, oclusão/GI (SSAO, GTAO, HBAO+, SSGI), sombras, SSR, bloom, resolução interna (1440p a 2160p), reconstrução temporal, Texturas 3D (CNN 2x / DDS) e clima dinâmico (`PageDown`: chuva, poças, tempestade e neve). |
| **Coop, DualSense e Foto** | Randomizer (`Rando`/`Chaos`), sincronia Photon (`F11`), ping tático (`G`/`H`), DualSense nativo (gatilhos L2/R2, vibração e LED) e Modo Foto com replay visual de 5s (`F12`). |

## Requisitos

- Cópia original de **RWBY: Grimm Eclipse** na Steam com o `Assembly-CSharp.dll` intacto. Se o arquivo tiver sido modificado por outro mod, use a verificação de integridade da Steam antes de instalar.
- Para compilar a partir do código: Windows com .NET Framework 4.x e PowerShell. Quem instala apenas o pacote pronto não precisa compilar nada.

## Instalação

### Pelo pacote pronto (1-Zip)

Baixe o arquivo `Farewell_v<versão>.zip` mais recente na página de Releases e extraia o conteúdo na pasta raiz do jogo (onde fica o `rwby-ge.exe`). Os seguintes arquivos entram na instalação:

- `winhttp.dll` e `doorstop_config.ini` na raiz do jogo.
- `rwby-ge_Data\Farewell\Core\*.dll` (bootstrap, loader e bibliotecas de apoio).
- `rwby-ge_Data\Plugins\farewell.dll`, `Farewell.hlsl` e arquivos de apoio.
- `rwby-ge_Data\Farewell\Skins\` com três skins: Labubu, Riven e Sahur. Autores e licenças em `THIRD-PARTY-NOTICES.md`.
- `THIRD-PARTY-NOTICES.md`.

O importador de modelos vem em `FarewellImporter_v0.3.0.zip`, na mesma página. Ele é opcional e pode ser extraído em qualquer pasta.

### Compilando do código-fonte

Com o jogo fechado, execute no PowerShell na raiz do repositório:

```powershell
./install-m1.ps1 -Game 'C:\caminho\RWBY_GE'
```

O script valida o `Assembly-CSharp.dll`, compila `FarewellBootstrap.dll`, `FarewellLoader.dll` e `farewell.dll` usando `build.ps1`, instala o Doorstop e os módulos na pasta do jogo e gera o pacote zip distribuível em `pacote\`.

## Atalhos principais

| Tecla | Função |
| :--- | :--- |
| `Insert` | Abre ou fecha o menu principal do Farewell |
| `F4` | Liga ou desliga o visual aprimorado |
| `F5` | Alterna ícones do PlayStation |
| `F6` | Prévia do HUD cooperativo |
| `F9` | Recarrega o shader `Farewell.hlsl` ao vivo |
| `F11` | Compartilhamento da dupla online via Photon |
| `F12` | Modo Foto e Replay Visual (configurável) |
| `PageDown` | Alterna o clima (limpo, chuva fraca, forte, tempestade) |
| `G` / `H` | Ping tático no coop |
| `J` | Transforma o Grimm na mira em aliado (ou dispensa) |
| `K` | Monta ou desce do Grimm |
| `L` | Alterna câmera lenta |
| `N` | Alterna primeira pessoa |

## Se o jogo não abrir

1. Adicione `-nofarewell` ou `--safe-mode` nas opções de inicialização da Steam para iniciar sem os módulos.
2. Crie ou mantenha `rwby-ge_Data\Plugins\farewell.disabled` para pular o mod; apague o arquivo para reativar.
3. Mude `enabled=false` no `doorstop_config.ini` para desligar o bootstrap por completo.
4. Mude `VisualEnabled=false` no `rwby-ge_Data\Farewell_Config.ini` se quiser abrir apenas sem os shaders.
5. Os registros de diagnóstico ficam em `rwby-ge_Data\Farewell\farewell_bootstrap.log` e `rwby-ge_Data\output_log.txt`.

## Reconstrução temporal e Texturas 3D (avançado)

O modo temporal 2 usa uma CNN residual com histórico reprojetado, profundidade e normais. O modo 3 usa [Anime4K Upscale CNN x2 S](https://github.com/bloc97/Anime4K/blob/7684e9586f8dcc738af08a1cdceb024cc184f426/glsl/Upscale/Anime4K_Upscale_CNN_x2_S.glsl) de bloc97 (MIT).

Em **Insert → Gráficos → Cor e lente → Texturas 3D**:

| Modo | Comportamento |
| :--- | :--- |
| 0 (padrão) | Somente anisotropia 16x |
| 1 | CNN 2x para personagens dos jogadores e armas |
| 2 | CNN 2x para os materiais elegíveis da cena |
| 3 | Procura arquivos `.dds` em `rwby-ge_Data\Farewell\Textures\` e usa CNN 2x quando não encontra |

Para exportar as texturas da cena atual, ative o `F4`, clique em **Exportar texturas da cena (PNG)** e aguarde a conclusão no log.

## Créditos e componentes de terceiros

Desenvolvido para *RWBY: Grimm Eclipse* com pipeline de modelagem e animações em **Blender 5.3**.

Avisos e licenças dos componentes de terceiros estão listados em [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
