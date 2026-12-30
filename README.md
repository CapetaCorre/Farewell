<p align="center">
  <img src="Marcas/Farewell-Ruby.png" alt="Farewell" width="460">
</p>

# Farewell 2.0

Mod para **RWBY: Grimm Eclipse** com loader próprio, skins 3D nos oito personagens, modos solo e local em dois monitores, missões extras, aliados Grimm, iluminação pós-processada, ampliação de texturas e suporte completo ao DualSense.

## Loader próprio e gerenciamento de módulos

O Farewell roda direto pelo seu próprio carregador (`FarewellBootstrap` e `FarewellLoader` via Doorstop), sem modificar o `Assembly-CSharp.dll` do jogo. O botão **MODS** aparece no menu principal e no menu de pausa (ESC) para ativar, desativar e configurar cada módulo separadamente (Skins, Gráficos, Coop e Solo).

Quando uma inicialização anterior falha antes de chegar ao menu, o Crash Guard avisa na tela e desativa o plugin de terceiros suspeito. Para abrir o jogo sem nenhum mod, use `-nofarewell` ou `--safe-mode` nas opções de inicialização da Steam, ou crie um arquivo `rwby-ge_Data\Plugins\farewell.disabled`.

## O que vem na versão 2.0

### Dois jogadores no mesmo PC (2 monitores)

O botão **2 JOGADORES • 2 MONITORES** no menu principal abre uma segunda janela do jogo no outro monitor e conecta as duas cópias em uma sala privada. Cada jogador escolhe o próprio dispositivo na tela de preparação (teclado e mouse ou um controle específico, incluindo dois DualSense). A cópia do jogador 2 roda com o save protegido contra gravação para não alterar seu progresso nem suas configurações. Requer conexão com a internet para a sala privada e dois monitores ligados.

### Missões extras

O botão **MISSÕES EXTRAS** traz quatro missões com ondas próprias nos mapas de Horda:

- **Trailer Vermelho**: neve dinâmica no chão e no ar, enfrentando cinco ondas de Beowolves na Floresta Esmeralda.
- **Limpeza na Floresta**: cinco ondas crescentes até a Ursa Major.
- **Caça a Fantasmas**: Grimm invisíveis em Mountain Glenn que só se revelam de perto, ao sofrer dano ou em breves intervalos, com limite de cinco minutos.
- **Beowolves Mutantes**: confronto direto contra a matilha mutante em Mountain Glenn.

Três quedas encerram a missão no solo. Na dupla local, a missão pode ser escolhida na tela de dois jogadores e o limite sobe para seis quedas.

### Grimm aliado, montaria e desafio

Em partida solo ou como jogador 1 na dupla local, `J` converte o Grimm na mira em aliado (até oito ao mesmo tempo) e `K` permite montar ou descer dele. Os aliados perseguem inimigos próximos, acompanham o jogador quando estão ociosos e recebem vida extra para aguentar o combate. No menu `Insert` (aba Parceiras & Solo), também é possível invocar aliados por tipo, dispensar o grupo e ajustar quantidade, vida, dano, velocidade e tamanho dos Grimm que nascerem na partida.

A mesma aba traz o modo sem aura (todo golpe vai direto na vida e o escudo não regenera), ajuste do tempo de renascimento, câmera lenta (`L`) e visão em primeira pessoa (`N`). No controle, segure `L3` e use o direcional: cima monta ou desce, esquerda recruta ou dispensa o aliado na mira, baixo alterna a câmera lenta e direita alterna a primeira pessoa.

### Horda solo

O botão **HORDA SOLO** no menu principal abre os modos Horda e Horda Infinita offline, com escolha entre cinco mapas em cada modo e seleção de onda inicial (1 a 50). Durante a partida, o menu `Insert` permite pular direto para a onda 10, 25 ou 50.

### Skins 3D, animações e armeiro

O sistema de esqueleto proxy com 19 ossos normalizados reaproveita skins 3D personalizadas nos oito personagens jogáveis, com pré-cache em RAM, troca suave com pulso de aura, suporte a múltiplos materiais e alternância entre modelo com ou sem arma nativa (`model_no_weapon.obj`). O repositório inclui o script `blender/import_glb_skin.py` para preparar modelos no Blender.

Cada skin aceita variações de movimento configuráveis (`anims.ini`) e temas próprios, com provador ao vivo no menu para comparar a pose tematizada com a original e ajustar braços, tronco e cabeça. No Armeiro, armas separadas podem ser equipadas com ajuste fino de mão, escala e rotação por par de skin e personagem.

### Gráficos, clima e texturas

O menu **Insert** (estilo Liquid Glass com três layouts, fontes do Windows, sete cores de destaque e comparação A/B ao vivo) concentra os controles visuais:

- **Iluminação e Pós-FX (`F4` / `F9`)**: ciclo dia e noite, oclusão ambiente e GI (SSAO, GTAO, HBAO+, SSGI), sombras configuráveis, reflexos SSR, bloom e recarregamento ao vivo do shader HLSL (`F9`).
- **Clima (`PageDown`)**: quatro estados (limpo, chuva fraca, chuva forte e tempestade). A chuva molha o piso progressivamente, forma poças com reflexo da cena e seca quando passa. Na missão Trailer Vermelho, a chuva dá lugar à neve acumulada no shader e flocos em volta da câmera.
- **Resolução interna**: renderização acima da resolução da tela (1440p, 1620p ou 2160p) com redução para o monitor.
- **Reconstrução temporal e Texturas 3D**: o modo temporal oferece reconstrução residual com histórico reprojetado e filtro estilo Anime4K. As texturas 3D permitem aplicar anisotropia 16x, ampliação neural 2x em tempo real (CNN) ou pacotes `.dds` exportados e ampliados fora do jogo.

### Cooperativo, DualSense e Modo Foto

Para partidas cooperativas de até quatro jogadores, o Farewell inclui o Randomizer (`Rando` e `Chaos`) com validação de integridade por hash via Photon (`F11`), efeitos de palco nas sinergias de especiais, marcador de parceiro fora da tela, asas de resgate e ping tático em roda radial (`G` e `H`).

Controles PS5 DualSense conectam direto via HID (USB ou Bluetooth, com Steam Input desativado), trazendo gatilhos adaptativos L2/R2 em combate, vibração reativa para golpes, danos e especial pronto, além da barra de LED na cor da personagem (pulsando em vermelho com aura baixa).

O Modo Foto (`F12`) funciona no online com captura instantânea e, no solo, libera o replay visual dos últimos 5 segundos com controle de câmera livre, filtros e gerador de capa `preview.png`.

## Requisitos

- Cópia original de **RWBY: Grimm Eclipse** na Steam com o `Assembly-CSharp.dll` intacto. Se o arquivo tiver sido modificado por outro mod, use a verificação de integridade da Steam antes de instalar.
- Para compilar a partir do código: Windows com .NET Framework 4.x e PowerShell. Quem instala apenas o pacote pronto não precisa compilar nada.

## Instalação

### Pelo pacote pronto (1-Zip)

Baixe o arquivo `Farewell_v2.0.0.zip` na página de Releases e extraia o conteúdo na pasta raiz do jogo (onde fica o `rwby-ge.exe`). Os seguintes arquivos entram na instalação:

- `winhttp.dll` e `doorstop_config.ini` na raiz do jogo.
- `rwby-ge_Data\Farewell\Core\*.dll` (bootstrap, loader e bibliotecas de apoio).
- `rwby-ge_Data\Plugins\farewell.dll`, `Farewell.hlsl` e arquivos de apoio.
- `THIRD-PARTY-NOTICES.md`.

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
