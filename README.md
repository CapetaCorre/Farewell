<p align="center">
  <img src="Marcas/Farewell-Ruby.png" alt="Farewell" width="460">
</p>

# Farewell: mod para RWBY: Grimm Eclipse

> **Codinome interno de testes:** `Farewell`

Mod gráfico, de skins 3D, animações, modo foto e recursos cooperativos (até 4 jogadores) para **RWBY: Grimm Eclipse**.

## Estado deste branch

Este é o branch de testes `dev/experimental`, na versão v1.5.2 do código. A horda solo, a chuva e as poças foram conferidas em partida solo no Windows. Ainda falta testar o online e parte dos menus com controle, e não há release publicada. O que mudou, o que foi conferido e o que falta testar está em [RETOMADA-FAREWELL.md](RETOMADA-FAREWELL.md).

## Principais Recursos (v1.5.2, branch dev/experimental)

- **Gerenciador nativo de MODS:** botão **MODS** no menu principal e no menu do ESC, com a lista de módulos do Farewell para ligar e desligar.
- **Opções por módulo:** cada módulo (Skins, Gráficos, Coop e Solo) tem o seu próprio painel de opções dentro de MODS.
- **Crash Guard e Modo Seguro:** quando a inicialização anterior falha, o loader avisa e desativa o mod de plugin suspeito (o próprio Farewell não é desativado sozinho). Também dá para abrir o jogo sem o Farewell (veja "Se o jogo não abrir").
- **Menu Liquid Glass (`Insert`):** refração de vidro em tela inteira com modo A/B ao vivo, 3 layouts (*Dock VisionOS*, *Sidebar* e *Quick Bar*), 4 fontes do Windows (`Segoe UI`, `Bahnschrift`, `Cascadia`, `Corbel`) + padrão, 7 cores de destaque e aba dedicada **Config**.
- **Skins 3D Reaproveitáveis nos 8 Personagens:** sistema de esqueleto proxy com 19 ossos normalizados, pré-cache em RAM zero-travada, crossfade suave com pulso de aura (`0.45s`), suporte a texturas multi-material, opção **Com Arma / Sem Arma da Skin Mod** (`model_no_weapon.obj`) e importador automatizado no Blender (`blender/import_glb_skin.py`).
- **Provador de Animações e Temas por Skin:** variações de movimento configuráveis por skin (*Hatsune Miku*, *Kasane Teto*, *Riven*, *Labubu Red Bull*, *Tung Angelical*), comparação **Tematizada vs. Original**, ajuste de braços/tronco/cabeça e persistência por skin.
- **Armeiro:** equipamento de armas separadas por skin (como a *Riven Dawnbringer Sword*) com ajuste fino de escala e rotação X/Y/Z.
- **Horda solo:** o botão **HORDA SOLO** no menu principal abre a Horda e a Horda Infinita sem internet, com escolha de mapa (cinco em cada modo) e onda inicial. Durante a partida, `Insert → Parceiras & Solo` pula para a onda 10, 25 ou 50.
- **Chuva e poças (`PageDown`):** quatro climas (limpo, chuva fraca, chuva forte e tempestade). O chão molha, junta poças com reflexo da cena e seca depois. De dia, a tempestade deixa o céu nublado e a cena continua clara.
- **Resolução interna:** o jogo pode ser desenhado em 1440p, 1620p ou 2160p e reduzido para a tela. 1620p e 2160p ainda não foram testados.
- **Randomizer (`Rando` e `Chaos`) para até 4 Jogadores:** sorteio automático entre `15s` e `45s`, suporte a personagens jogáveis licenciados no pool, validação de integridade por hash via Photon (`F11`) e modo **Chaos** com trocas escalonadas em inimigos próximos.
- **Festival das Duplas & HUD Cooperativo:** efeitos de palco na sinergia de especiais (com prévia local para testar sozinho), asas de resgate, marcador de parceiro na borda, ping tático com roda radial (`G` / `H`), e suporte completo a **DualSense** (gatilhos, LED e vibração).
- **Modo Foto + Replay Visual (5s) & Provador 360°:** rebobinamento visual de pose + VFX em partida solo (`F12`), captura instantânea sem travar no online, 3 filtros de câmera, gerador de capa `preview.png` e rastro de esquiva.
- **Iluminação e Pós-FX (`F4` / `F9`):** ciclo dia/noite, oclusão/GI, sombras configuráveis, bloom com skip em zero e recarregamento seguro de shader HLSL (`F9`).

## Requisitos

- **Jogo da Steam com o `Assembly-CSharp.dll` original.** Se o arquivo foi alterado por outro mod, use na Steam a opção de verificar a integridade dos arquivos do jogo.
- **O gvkModAPI (GVK) não é mais pré-requisito neste branch.** O Farewell traz o seu próprio loader. O GVK troca o mesmo arquivo do jogo, então os dois não convivem na mesma instalação.
- **Para compilar:** Windows com .NET Framework 4.x e PowerShell. Quem só instala o pacote pronto não precisa disso.

## Instalação

### Pelo pacote 1-Zip

O pacote `Farewell_M1_1Zip.zip` é gerado pelo `install-m1.ps1` dentro da pasta `pacote\`. Ele não fica guardado no git e ainda não existe release publicada deste branch.

Extraia o zip na raiz do jogo (a pasta onde fica o `rwby-ge.exe`). Entram estes arquivos:

- `winhttp.dll` e `doorstop_config.ini` na raiz do jogo.
- `rwby-ge_Data\Farewell\Core\*.dll` (bootstrap, loader e bibliotecas de apoio).
- `rwby-ge_Data\Plugins\farewell.dll`, `Farewell.hlsl` e os arquivos de apoio.
- `THIRD-PARTY-NOTICES.md` com os avisos dos componentes de terceiros.

### A partir do código

Com o jogo fechado, em um PowerShell na pasta do repositório:

```powershell
./build.ps1 -Game 'C:\caminho\RWBY_GE'
./install-m1.ps1 -Game 'C:\caminho\RWBY_GE'
```

O `install-m1.ps1` já chama o `build.ps1`, então o primeiro comando só serve para compilar sem instalar. O instalador segue esta ordem:

1. Confere a pasta do jogo e o `Assembly-CSharp.dll`. Se ele já é o original, segue em frente. Se foi modificado, exige o backup limpo em `<jogo>\backup\Managed\Assembly-CSharp.dll`.
2. Compila as três DLLs. Se a compilação falhar, nada é alterado na pasta do jogo.
3. Restaura o `Assembly-CSharp.dll` original quando preciso. Se o arquivo do jogo já é o original e ainda não existe backup, cria o backup em `<jogo>\backup\Managed\`.
4. Instala o Doorstop (`winhttp.dll` e `doorstop_config.ini`).
5. Copia os arquivos para `rwby-ge_Data\Farewell\Core\` e `rwby-ge_Data\Plugins\`. O `anims.ini` do pacote só é copiado para skins que já têm pasta no jogo.
6. Gera o `pacote\Farewell_M1_1Zip.zip`.

Se o `Assembly-CSharp.dll` do jogo for desconhecido e não houver backup, o instalador para. A opção `-AllowUnknownAssembly` segue mesmo assim, sem restaurar nada, por sua conta e risco.

O `install-m1.ps1` e o `build.ps1` foram usados no Windows para gerar e instalar esta versão.

### Instalador legado

O `install-loader.ps1` é o caminho antigo. Ele aplica um patch dentro do `Assembly-CSharp.dll` e não usa o Doorstop. Não misture os dois instaladores. O script avisa quando encontra o Doorstop na raiz do jogo, porque nesse caso ficam duas cópias do `FarewellLoader.dll` e a da pasta `Managed\` pode passar a valer. Para voltar ao caminho atual, rode o `install-m1.ps1` de novo.

## Como usar

- **MODS** no menu principal ou no ESC abre a lista de módulos e as opções de cada um.
- **`Insert`** abre o menu do Farewell na partida.
- **`F4`** alterna o visual.
- **`F12`** é a tecla padrão do Modo Foto e pode ser trocada nas configurações.

## Se o jogo não abrir

- Nas opções de inicialização do jogo na Steam, coloque `-nofarewell` ou `--safe-mode` para abrir sem os mods.
- Se existir o arquivo `rwby-ge_Data\Plugins\farewell.disabled`, o jogo abre limpo. Apague esse arquivo para sair do Modo Seguro.
- Trocar para `enabled=false` no `doorstop_config.ini` desliga o bootstrap.
- Trocar para `VisualEnabled=false` no `rwby-ge_Data\Farewell_Config.ini` desliga os shaders.
- Os registros ficam em `rwby-ge_Data\Farewell\farewell_bootstrap.log` e `rwby-ge_Data\output_log.txt`.
- O aviso do Crash Guard aparece quando a inicialização anterior não terminou bem. Se o suspeito for um mod da pasta de plugins, ele fica desativado até ser ligado de novo em MODS. Se o suspeito for o próprio Farewell, nada é desativado sozinho: use o Modo Seguro do aviso ou as opções acima.

## Reconstrução temporal

O modo 2 usa uma CNN residual com histórico reprojetado, profundidade e normais. O modo 3 também usa [Anime4K Upscale CNN x2 S](https://github.com/bloc97/Anime4K/blob/7684e9586f8dcc738af08a1cdceb024cc184f426/glsl/Upscale/Anime4K_Upscale_CNN_x2_S.glsl) de bloc97 (MIT). A saída permanece na resolução nativa. A reprojeção acompanha a câmera. Objetos animados podem deixar rastros.

Com o jogo fechado, `instalar-cnn.ps1` salva um backup e verifica as cópias. O F9 recarrega o HLSL e os pesos após a instalação da DLL compatível.

O `instalar-cnn.ps1`, a pasta `tools/` e a pasta `registro/` são arquivos locais do autor e não fazem parte do repositório.

Na raiz, com PyTorch CPU, Pillow e NumPy, execute `python tools/train_3d_neural.py` para treinar ou `python tools/verify_neural.py` para validar o binário existente no Windows. O treino usa os arquivos locais de registro. A validação usa 48 recortes de uma imagem separada com esferas sintéticas. A referência usa 4×4 amostras e 64 raios por ponto no plano. As métricas não medem o desempenho ou a qualidade dentro do jogo.

## Texturas 3D

No menu **Insert → Gráficos → Cor e lente → Texturas 3D**, escolha o modo. A reconstrução temporal e a ampliação de texturas são independentes.

| Modo | Comportamento |
|---|---|
| 0 (padrão) | Somente anisotropia 16× |
| 1 | CNN 2× para personagens dos jogadores e armas |
| 2 | CNN 2× para os materiais elegíveis da cena |
| 3 | Procura DDS por nome e usa CNN 2× quando não encontra um pacote utilizável |

A fila processa até uma textura por quadro. O orçamento padrão de 256 MiB cobre as substituições, mipmaps e superfícies temporárias do upscaler. Não inclui buffers da câmera, alinhamento do driver ou recursos do jogo. O modo 3 pode carregar DDS sem o arquivo neural. Em caso de ausência dos pesos, as texturas sem DDS continuam originais. O F9 invalida o cache após uma troca bem-sucedida.

### Pacotes DDS

1. Com F4 ativo, use **Exportar texturas da cena (PNG)** e mantenha a cena aberta até a mensagem de conclusão no log. Confira `rwby-ge_Data/Farewell/TextureDump/manifest.tsv`. Texturas com o mesmo nome compartilham o arquivo.
2. Em Python 64 bits com PyTorch, NumPy e Pillow 13, execute na raiz do projeto, ajustando o caminho se necessário. O script fica na pasta `tools/`, que é local do autor e não faz parte do repositório.

```powershell
python tools/upscale_textures_ai.py "D:\SteamLibrary\steamapps\common\RWBY_GE\rwby-ge_Data\Farewell\TextureDump"
```

3. Selecione o modo 3 e use F9. O jogo lê `rwby-ge_Data/Farewell/Textures/<nome>.dds`. Para recarregar sem recompilar, alterne para 0 e volte ao modo 3.

O script verifica o SHA-256 dos pesos [realesr-animevideov3 do Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN/releases/tag/v0.2.5.0). A rede executa em blocos 4× e entrega 2× por padrão com Lanczos. Use `--scale 4` para manter a saída 4×. O exportador gera a cadeia completa de mipmaps, DXT1 para opacos e DXT5 para alfa. Os blocos seguem a orientação de memória do Unity. Arquivos DDS externos com outra orientação podem aparecer invertidos.

O verificador também executa uma leitura real da saída D3D11 WARP x86, compara com PyTorch, testa pacotes válidos e inválidos e simula o ciclo de vida dos materiais. O teste de frequência usa um padrão sintético. Os números não medem qualidade visual ou tempo de quadro em jogo.

## Créditos e Desenvolvimento

Desenvolvido com assistência de IA usando **Google Antigravity** (agentes **Neon**, **Helium** e **Carbon**) e **GPT**, com testes contínuos em *RWBY: Grimm Eclipse* e pipeline em **Blender 5.3**.

Componentes de terceiros: ver [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
