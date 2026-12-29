<p align="center">
  <img src="Marcas/Farewell-Ruby.png" alt="Farewell" width="460">
</p>

# Farewell — Mod para RWBY: Grimm Eclipse

> **Codinome interno de testes:** `Farewell`

Mod gráfico, de skins 3D, animações, modo foto e recursos cooperativos (até 4 jogadores) para **RWBY: Grimm Eclipse**.

## Principais Recursos (v1.3.2)

- **Menu Liquid Glass (`Insert`):** refração de vidro em tela inteira com modo A/B ao vivo, 3 layouts (*Dock VisionOS*, *Sidebar* e *Quick Bar*), 4 fontes do Windows (`Segoe UI`, `Bahnschrift`, `Cascadia`, `Corbel`) + padrão, 7 cores de destaque e aba dedicada **Config**.
- **Skins 3D Reaproveitáveis nos 8 Personagens:** sistema de esqueleto proxy com 19 ossos normalizados, pré-cache em RAM zero-travada, crossfade suave com pulso de aura (`0.45s`), suporte a texturas multi-material, opção **Com Arma / Sem Arma da Skin Mod** (`model_no_weapon.obj`) e importador automatizado no Blender (`blender/import_glb_skin.py`).
- **Provador de Animações e Temas por Skin:** variações de movimento configuráveis por skin (*Hatsune Miku*, *Kasane Teto*, *Riven*, *Labubu Red Bull*, *Tung Angelical*), comparação **Tematizada vs. Original**, ajuste de braços/tronco/cabeça e persistência por skin.
- **Armeiro:** equipamento de armas separadas por skin (como a *Riven Dawnbringer Sword*) com ajuste fino de escala e rotação X/Y/Z.
- **Randomizer (`Rando` e `Chaos`) para até 4 Jogadores:** sorteio automático entre `15s` e `45s`, suporte a personagens jogáveis licenciados no pool, validação de integridade por hash via Photon (`F11`) e modo **Chaos** com trocas escalonadas em inimigos próximos.
- **Festival das Duplas & HUD Cooperativo:** efeitos de palco na sinergia de especiais (com prévia local para testar sozinho), asas de resgate, marcador de parceiro na borda, ping tático com roda radial (`G` / `H`), e suporte completo a **DualSense** (gatilhos, LED e vibração).
- **Modo Foto + Replay Visual (5s) & Provador 360°:** rebobinamento visual de pose + VFX em partida solo (`F12`), captura instantânea sem travar no online, 3 filtros de câmera, gerador de capa `preview.png` e rastro de esquiva.
- **Iluminação e Pós-FX (`F4` / `F9`):** ciclo dia/noite, oclusão/GI, sombras configuráveis, bloom com skip em zero e recarregamento seguro de shader HLSL (`F9`).

## Pré-requisito Obrigatório

- **gvkModAPI (GVK):** este mod depende do **gvkModAPI** instalado no seu *RWBY: Grimm Eclipse*. O GVK **não** acompanha este repositório — baixe e instale o GVK separadamente antes de copiar o **Farewell**.

## Instalação (Release `v1.3.2`)

1. Instale o **gvkModAPI** no *RWBY: Grimm Eclipse*.
2. Baixe `Farewell_v1.3.2.zip` na aba **Releases**.
3. Extraia `farewell.dll` e `LuzDaDupla.hlsl` dentro de:
   `...\SteamLibrary\steamapps\common\RWBY_GE\rwby-ge_Data\Plugins\`
4. Abra o jogo e aperte **`Insert`** para abrir o menu (ou **`F4`** para alternar o visual e **`F12`** para o Modo Foto).

## Créditos e Desenvolvimento

Desenvolvido com assistência de IA usando **Google Antigravity** (agentes **Neon**, **Helium** e **Carbon**) e **GPT**, com testes contínuos em *RWBY: Grimm Eclipse* e pipeline em **Blender 5.3**.
