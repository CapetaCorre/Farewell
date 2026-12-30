# Farewell: retomada de 30/12/2026 (v1.5.2)

Branch de teste `dev/experimental`, sobre o checkpoint `c43fe68`. As quatro primeiras seções são da 1.5.1, compilada em Linux e sem teste em jogo. O restante é da 1.5.2, compilada e jogada no Windows em partida solo. Online não foi testado. Não é uma release validada.

## O que foi encontrado

A separação das configurações por mod estava ligada de ponta a ponta (os quatro painéis registram e abrem). O que travava o teste em jogo era outro ponto:

- `FarewellInputLock.Release()` armava o quadro de carência antes de conferir se a trava estava presa. Como `Luz` chama `Release()` todo quadro com o menu fechado, o jogo ficava com os comandos bloqueados o tempo todo.
- A seleção do menu era limpa a cada quadro e nunca voltava.
- Os indicadores de painel aberto não eram lidos por ninguém. Insert, foto, F4 a F11 e ping continuavam ativos por cima do painel nativo.
- O loader deixava abrir as opções de um mod desativado, e um erro ao criar o painel deixava a tela vazia.

## O que mudou

- `src/FarewellInputLock.cs`: carência só depois de uma liberação real. Guarda e devolve a seleção.
- `src/Luz.cs`: `Update` e `LateUpdate` com `try/finally` para sempre sincronizar a trava. Atalhos bloqueados enquanto um painel nativo está aberto. Novo `ToggleDuoOnlineFromNative()`. Erro do Harmony agora vai completo para o log.
- `src/PhotoReplay.cs`: `ExitPhotoMode` devolve o controle e o `Time.timeScale` mesmo se a restauração visual falhar.
- `src/NativeModConfigPanels.cs` e `src/NativeGraphicsMenu.cs`: removido o campo `OptRow.Checked` (fim do aviso CS0649). Novo `IsAnyNativeUiOpen()`. A linha Squad Online usa o mesmo caminho do F11. O log mostra quantos painéis foram registrados.
- `src/FarewellLoaderBridge.cs`: escolhe o loader inicializado, avisa se houver duas cópias, registra no log o que não encontrar e lê `ApiVersion`.
- `loader/FarewellLoader.cs`: `ApiVersion = 2`. Opções só para mod ativo. Recuperação para a lista se o painel falhar.
- `loader/FarewellBootstrap.cs`: Harmony fora dos campos estáticos, caminho de reserva pelo `DOORSTOP_INVOKE_DLL_PATH`, aviso de instalação misturada, limite no tamanho do log.
- `build.ps1`, `install-m1.ps1`, `install-loader.ps1`: validam e compilam antes de escrever no jogo. Arquivo obrigatório ausente vira erro.
- `README.md`, `pacote/`, `THIRD-PARTY-NOTICES.md`: versão 1.5.1, GVK deixa de ser requisito, avisos de licença.

## Como foi verificado

- As três DLLs compilaram sem erro contra os assemblies de uma instalação limpa do jogo (hash do `Assembly-CSharp.dll` igual ao esperado pelos instaladores).
- A compilação foi feita com Mono `mcs` em Linux, em C# 5, e não com o `csc` do Windows que o `build.ps1` usa. As DLLs em `pacote/` são desse build. Antes de testar, rode `./build.ps1 -Game '<pasta do jogo>'` no Windows para gerar as DLLs pelo caminho oficial.
- Os três scripts PowerShell passaram só por análise de sintaxe. Nenhum foi executado.
- Duas revisões independentes do código aprovaram as mudanças.

## Travamento na abertura (corrigido depois do cc15caf)

O jogo congelava logo após carregar o `FarewellLoader.dll`. `FarewellBootstrap` chamava `UnpatchSelf()` de dentro do próprio postfix de `ApplicationManager.Awake()`, e o MonoMod espera as chamadas ativas do método terminarem antes de remover o hook. A chamada foi retirada: o hook fica instalado e `s_bootInvoked` ignora as repetições. Não remover hooks do Harmony de dentro deles mesmos.

Conferido no Windows, com build do `csc` e instalação pelo `install-m1.ps1`: duas aberturas seguidas até o menu, 4/4 painéis registrados. Partida, painéis e controle ainda não foram testados.

## Partida solo congelada no início (corrigido e confirmado em partida)

`IsEscPausePanelOpen()` em `src/FarewellExtras.cs` usava `activeInHierarchy`, mas o painel do ESC fica sempre ativo e é escondido só pelo `CanvasGroup`. Com `AutoRealPauseSolo`, o `Time.timeScale` ia para 0 no começo da partida. Agora usa `AllowPlayerControl` do controlador do ESC. O Modo Foto também deixou de apagar o estado da pausa solo, que congelaria o jogo ao sair.

## Personagem travada e invencível no R1

A troca de personagem no meio da partida mudava só `CharacterDefinitionID`. As melhorias da
personagem anterior continuavam em `PlayerData`, e `ApplyCharacterUpgrade` colocava o ataque em
dupla dela na nova. A corrotina `Weiss.TeamAttack` achava animação nula, estourava
`NullReferenceException` e deixava `HitState`, layer e `IsTeamAttacking` presos.
Agora a troca usa `ApplicationManager.SelectCharacterDefinition`, e `src/UpgradeGuard.cs` recusa
melhoria que não pertence à personagem. O XP que a versão antiga gravou no perfil da personagem
errada não tem como ser recuperado.

## Fantasmas nos personagens e chão cinza na chuva

No `OnRenderImage` do D3D11 a linha 0 da textura é a base da imagem. O HLSL reconstruía a posição
como se fosse o topo, então a câmera "olhava para cima": fresnel e filme de água no máximo perto
da câmera, SSR copiando personagens no chão e reprojeção temporal errada na vertical. Corrigido em
`ReconstructWorldPos`, `viewRay`, SSGI, reprojeção e `SunScreenPos`. O SSR agora marcha no espaço
do mundo com limite de espessura. O vidro do painel não espelha mais a cena.

## Poças de chuva

O "piso úmido" antigo somava luz clara em toda superfície virada para cima, e chão e copas
pareciam nevados. Agora o molhado só escurece, e as poças (`PuddleMask`, `RainRipples`,
`TraceReflection`) aparecem em trechos planos, com reflexo da cena. Compila nas 12 entradas
e foi visto em partida (F9), com a personagem refletida na água. Resta um chuvisco claro em alguns tufos de capim. O zip M1 precisa ser gerado de novo com este HLSL (`install-m1.ps1`).

## Modo Foto pelo controle

Direcional esq./dir. escolhe a opção e X confirma. Círculo sai (ao soltar, para não virar
contra-ataque), Quadrado filtro, Triângulo HUD, L3 girar, R3 centralizar, L2/R2 altura,
direcional cima/baixo FOV, L1/R1 quadro. As ações passam todas por `ActivateOption`.

## Replay e shaders no Modo Foto

O replay não voltava porque a gravação vinha desligada (um quadro só), o corte por memória zerava o buffer e pausa ou painel gravavam o personagem parado. Agora grava por padrão (`PhotoReplay5s` no INI, nome novo para ignorar o `False` antigo), com relógio próprio que para em pausa e painel. L1/R1 segurado atravessa os 5 s; há Início e Reproduzir na barra (Espaço no teclado). Create abre e fecha a foto. F4 e o botão Shaders funcionam na foto; os materiais da cópia são atualizados porque `Visual.Restore` destrói os antigos. **Falta ver em partida.**

Level por personagem: a troca no meio da partida usa `SelectCharacterDefinition`, que muda ID, XP e melhorias juntos, então cada uma grava no próprio perfil. Conferido no código do jogo; falta ver em partida.

## Resolução interna (2K / 3K / 4K)

`src/RenderScale.cs`: em `Canvas.willRenderCanvases` a câmera do jogo recebe uma `RenderTexture` maior; a câmera `Farewell_Presenter` reduz para a tela em `OnPostRender` e devolve `targetTexture = null`. Fora do desenho a câmera fica na resolução da tela, então `POITarget` e `InteractIcon` não mudam. Config `RenderResolution` (0 nativa, 1 = 1440p, 2 = 1620p, 3 = 2160p; padrão 0). Menus: IA & Texturas > Resolução Interna e F1 > Resolução interna. Só vale com os shaders ligados. Em 4K o modo Anime4K 2x vira Temporal 3D (evita imagem de 8K). No HLSL, `PxScale()` mantém AO, bloom, DoF e sombra de contato do mesmo tamanho. Log de sucesso: `[Farewell/Resolucao] Interna 2560x1440 -> tela 1920x1080`. **Testado em partida em 30/12/2026** (Forever Fall e Emerald): HUD no lugar, foto funciona, 0 exceções, ~2,4 GB de memória virtual. FPS no início do Forever Fall: nativa 90 seco / 83 tempestade; 2K 76 / 73; shaders desligados 112. O ini do usuário está em 2K. 3K e 4K não foram testados.

## Poças: enchimento e reflexo

`UpdateWeather` não pula mais para 28% de água na troca manual: o chão molha antes, as poças completam em ~70 s (chuva fraca), ~40 s (forte) e ~25 s (tempestade), e secam em até ~2 min. No HLSL, `TraceWater` alcança 70 m (antes 12), some perto da borda da tela (repetir a borda criava faixas verticais, visto em captura) e `WaterSky` põe nuvens no lugar da cor lisa; de noite a cena refletida tem reforço e a lua brilha na água. Poças vão até 110-180 m (antes 35-70) e não são mais cortadas na borda de baixo da tela; sem jitter, que dava chuvisco no reflexo das personagens. O rastro em volta do corpo era a água atrás da personagem refletindo a própria personagem: `surfZ > originZ` recusa esse acerto. O histórico temporal também perde confiança quando a cor foge da vizinhança. Ajustes: `f = 0.14 + 0.78*...` (força), `lerp(1.0, 1.25, night)` (reforço noturno), `wetRate` no C# (tempo).

Corrigido jogando em 30/12/2026, com captura antes e depois:

- **Causa do halo e do reflexo picotado:** a profundidade vem partida em dois canais (RG) e era lida com filtro linear, o que inventa distâncias em volta de todo contorno. `ReadDN`/`ReadDepth` leem o pixel exato. Não voltar a usar `Tex1.SampleLevel` para profundidade.
- `TraceWater` anda em passos iguais em pixels (88), tem folga para os degraus de ~2 cm da profundidade e devolve `hidden`: onde o caminho está tapado a água escurece em vez de ganhar cor de céu.
- `WaterSky` mais escuro que a neblina (antes a água parecia leite) e `WaterEdge` lateral estreito.
- `LowGrass` tira a água do meio do capim baixo sem apagar a poça atrás da personagem.
- Sombra de contato limitada a 0,6 m (antes aceitava até 9 m).
- Tempestade à noite não escurece mais até o breu (`ApplyStormLightingOverlay`).
- `ShaderBridge.CompileBlob` guarda o bytecode: F4 e modo foto não congelam mais por segundos.

Tempo conferido: tempestade ~25 s. Limite que fica: o reflexo só mostra o que está na tela.

## Horário parado

Com o ciclo desligado, o Horário e os botões Dia/Noite da foto não faziam nada. Agora `HoldTimeOfDay` mantém o horário parado; desligar o ciclo congela onde está. No painel do Insert, "Manter horário parado" em OFF devolve a luz original do mapa. Visto em partida em 30/12/2026, de dia e às 23h.

## Chuva de dia

Sem ciclo nem horário parado, `ApplyStormLightingOverlay` cortava a luz de novo a cada quadro, até apagar o sol. Agora parte sempre da luz original do mapa. De dia o sol perde um terço da força e o ambiente fica cinza-azulado com a mesma luminância. O `nightFactor` do HLSL usa a luz sem chuva (`SetDryLight`), para a tempestade não virar noite.

Medido em Forever Fall ao meio-dia (média da cena, 0 a 255): seco 30, fraca 35, forte 49, tempestade 70. Às 23h em Montanha Glenn a tempestade continua legível. O caso exato do acúmulo (ciclo e horário parado desligados) foi corrigido no código, mas não foi visto em partida.

## Reflexo no capim

Mesmo sem chuva, o SSR geral tratava as folhas de capim como piso liso e copiava a personagem nelas. `SmoothAround` mede se a vizinhança é plana e tira o reflexo de onde não é.

## Horda solo

`src/HordaSolo.cs`, feito só com o código do jogo. Botão no menu principal, telas de modo e de mapa, onda inicial de 1 a 50 e `JumpTo` para pular onda. Pontos que custaram a achar:

- A onda atual é a variável local `<currentWave>` do iterador `WaitForWaves_Coroutine`. O gancho fica no `MoveNext` dele: no método que cria o iterador ele não capturava nada.
- `m_startingWave` só é lido depois da contagem.
- O jogo não inicia o laço enquanto um painel está aberto no começo da partida. Nesse caso `JumpTo` guarda o pedido para `StartChallenge`.
- Na infinita, a onda 5 e a 25 têm o mesmo índice. O fim do pulo é conferido na variável do laço, não em `m_currentWave`.
- `ChangeLocalState` ignora a troca para um estado do mesmo tipo, por isso são duas classes de tela.

Visto em partida: defesa começando na 5 e pulando para a 10 com as quatro estações ligadas, vitória e derrota voltando ao menu, infinita pulando da 1 para a 25 no meio da luta e para a 10 durante a contagem. Nenhuma exceção no log. FPS em Forever Fall na tempestade, em combate: 95 a 98.

## Depois da 1.5.2: dupla local, Grimm aliado e missões extras

Ainda sem commit e sem número de versão novo. Arquivos novos: `src/DuplaLocal.cs`, `src/GrimmLab.cs` (inclui a primeira pessoa) e `src/Missoes.cs`.

- Dupla local: segunda cópia do jogo mais sala Photon privada. A cópia 2 nunca grava o save. A janela do jogador 1 fica sem borda durante a dupla e volta ao que era no fim.
- `Damage` roda na cópia dona da vítima. Por isso aliados, ajustes, missão atual e texto do topo vão para a cópia 2 pelo evento Photon 177.
- Golpe de Grimm é feito para a aura do jogador (500 a 1500). O aliado recebe seis vezes a vida, senão morre no primeiro.
- Missões: com uma armada, `GameChallengeAction.OnActivated` não roda e as ondas de `Missoes.cs` assumem. O bloqueio só vale em sala offline ou na dupla local.
- Neve: `WeatherParams.w` negativo no shader. Só aparece com o módulo Gráficos ligado.
- Neve refeita depois da 2.0.0: `ApplySnow` no HLSL faz textura, relevo, brilho e sombras. `src/SnowTrail.cs` gera a máscara de personagens (t2) e o mapa de pegadas (t3). Vista em partida e no modo foto, de dia e à noite, só no Trailer Vermelho solo. Falta ver em dupla local.
- Desempenho em 2K: medições e plano em `ARQUITETURA-OTIMIZACAO.md`.
- Na horda, `AreAllPlayersDead` encerrava a partida antes do tempo de renascer. Com um tempo escolhido no painel, isso não acontece mais.
- F1 a F11 já têm função em outros módulos. As teclas novas são J, K, L e N.

Visto em partida, com um controle simulado: as quatro missões abrindo, vitória e derrota por tempo, a missão da neve completa nos dois monitores, aliados lutando, montaria, sem aura, renascimento e primeira pessoa. Falta testar com controles físicos, dois DualSense, jogador 2 no teclado, queda de internet no meio da partida e só um monitor ligado. As ondas foram vencidas por comando de teste, então a dificuldade das missões ainda precisa ser jogada.

Do GVK, ainda não temos: cabeção, chibi, escala da personagem, câmera invertida, cronômetro, atalhos para comandos e troca de músicas e sons.

## Versão 2.0.0 (auditoria de código e lançamento)

- Versão consolidada para `2.0.0` (`Luz.BuildId`, `FarewellLoader.cs`, `farewell_description.txt`), com pacote distribuível `pacote/Farewell_v2.0.0.zip`.
- Correções de auditoria aplicadas sem alterar comportamento de gameplay:
  - `src/HordaSolo.cs` e `src/Missoes.cs`: cache de `MainMenuPanel` (`GetMainMenuPanel()`) evitando `FindObjectOfType` a cada 0,25s no menu principal.
  - `src/DuplaLocal.cs`: cache de `MyPad()` evitando alocação de listas por frame em `PrefixActiveDevice` e `DualSenseManager.Mine`; validação de tamanho e `CultureInfo.InvariantCulture` em `Parse()`; `Dispose()` em `StopChild()`; checagens de nulo em `PhotonNetwork.room`, `s_fiActive`, `s_window` e `Farewell.ActiveInstance`.
  - `src/GrimmLab.cs`: checagem única de `FindSaddle` por montaria (`s_saddleSearched`), limpeza de `s_ownHealth` ao remover aliados mortos, distância ao quadrado em `PostfixAggro` e `Nearest`, cache estático de `FieldInfo[]` em `FirstPerson`, reset de `SlowMotion` / `Time.timeScale` na troca de cena e `Shutdown()` chamado em `Farewell.OnDisable()`, além de checagens defensivas de nulo.
  - `src/Missoes.cs`: `HashSet<GrimmCharacter>` (`s_aliveSet`) para lookup O(1) em `PostfixIdle`, cache da string do HUD evitando alocações por frame, limpeza periódica de inimigos destruídos em `s_ghosts`, cache de `LevelDefinition` e `Text[]` em `MissoesPanel`, reuso de `NavMeshPath` em `SpawnPoint` e validação de índice em `Start()`.
  - `src/Visual.cs`: reuso de `snowTex` e `snowMat` entre recriações de partícula para evitar vazamento de recursos GPU.
  - `src/DualSense.cs`: proteções contra `hid` ou `Path` nulos e predicado `skip` nulo em `TryOpen`.
- `README.md` reescrito para a versão 2.0 sem referências ao GVK, documentando apenas o loader próprio e os recursos ativos.

## Versão 2.1.0 (importador de modelos e armas nas skins)

- `importer/`: conversor próprio de modelos 3D para o pacote `.fwm`, lido por `src/SkinPackageFile.cs`.
- `src/SkinWeapons.cs`: a arma do jogo acompanha a mão da skin, e as manoplas da Yang (prefab `Yang_PJs`) são ajustadas ao antebraço da skin.
- `skin.ini` aceita `modWeapon=<personagem>`: a arma que veio no modelo só aparece nesse personagem.
- Visto em partida solo com Ruby, Weiss, Blake e Yang. Jaune, Nora, Pyrrha e Ren foram conferidos só pelos dados dos prefabs. Falta testar a opção "Ocultar arma incluída na skin", as skins novas em dupla e online.
- O jogo ainda fica preso ao fechar pela janela. Ver a versão 2.1.1.

## Versão 2.1.1 (revisão geral: travadas, vazamentos e opções perdidas)

Tudo abaixo saiu de leitura do código. Falta jogar com esta versão antes de publicar.

- Travadas: os shaders compilados ficam guardados em `Farewell\ShaderCache` (`src/ShaderCache.cs`) e são preparados em segundo plano; `VasGuard` lê a memória em partes; a procura do DualSense só acontece quando a lista de controles muda; os menus gravam o arquivo de opções uma vez, e não a cada passo.
- Fechar o jogo: `CloseHandle` do DualSense esperava uma leitura que podia nunca terminar. Agora a leitura é cancelada antes. É a causa provável do jogo preso ao fechar; confirmar com o controle ligado e dormindo.
- Memória: skin em uso não sai mais do cache, a limpeza de memória não entra mais em ciclo com as texturas 2x, os gráficos soltam os objetos do D3D11 ao recriar a tela.
- Lixo por quadro: `src/FieldBox.cs` lê e escreve campos privados do jogo sem alocar (com volta para reflexão); textos do HUD só são montados quando o número muda.
- Luz: some o quadro claro que aparecia na chuva a cada 0,25 s; as luzes do mapa voltam ao valor original ao sair do ciclo de noite; a luz ambiente não é mais restaurada na cena errada.
- Opções que não eram salvas: clima, chuva, neblina, reflexo molhado e brilho emissivo. `Restaurar` agora volta todas. O arquivo é gravado ao lado e trocado no fim.
- Skins: o sorteio devolve a escolha do jogador ao ser desligado; `Recarregar` atualiza todos os personagens; perfil carregado pelo menu nativo também aplica as skins.
- Dupla: em sala de 3 ou 4, aura e especial vão para todos. O formato da mensagem é o mesmo da 2.1.0.
- Isolamento: erro num módulo não para os outros, e cada um registra o próprio erro no log sem repetir a cada quadro.
- Placar: a economia do placar invisível só vale durante a partida, para não deixar o placar final parado.
- Loader: fechar o jogo nos primeiros 5 s não acusa mais travamento; o aviso do Crash Guard só diz que desativou um mod quando desativou.

## Pendências

1. Teste em jogo, o mesmo da sessão anterior: abrir Mods, entrar e voltar em cada um dos quatro painéis duas vezes, com teclado e com controle. Conferir se os comandos voltam ao fechar, se o foco retorna e se os atalhos ficam bloqueados só com o painel aberto.
2. Conferir no `output_log.txt` as linhas da ponte (loader escolhido, `ApiVersion`, painéis registrados N/4).
3. Crash Guard: o aviso agora só diz que um mod foi desativado quando isso aconteceu. Se o próprio `farewell.dll` falhar ao iniciar, ele continua ligado e o aviso informa isso. Falta testar em jogo. `DisableVisualInConfig` continua sem uso.
4. Ficaram para depois do teste em jogo: navegação explícita do uGUI, ajuste de valores pelo direcional do controle, fechar o menu Insert pelo controle, pausa no solo com painel nativo aberto.
5. `install-loader.ps1` é o caminho antigo e não copia o Harmony. Usar `install-m1.ps1`. Não rodar os dois na mesma instalação.
6. Antes de publicar uma release, copiar os arquivos LICENSE originais das dependências.
7. Horda: começar numa onda alta da defesa dá 0 de Lien, então não há dinheiro para canhões no início. Falta testar compra de canhão, controle nas telas novas e os mapas do Merlot.
8. **Requisito para subir à `main` (pedido do usuário): as skins têm que voltar.** Elas não foram apagadas. O mod passou a ler `rwby-ge_Data/Farewell/Skins`, que está vazia, e as seis skins (72 MB) continuam em `rwby-ge_Data/LuzDaDupla/Skins`. O `pacote/Skins` só tem os `anims.ini`, e o `install-m1.ps1` não migra a pasta antiga. Antes da main: fazer o instalador copiar (sem apagar a origem) `LuzDaDupla/Skins`, `LuzDaDupla/Weapons` e `LuzDaDupla_Armory.ini` (que no destino se chama `Farewell_Armory.ini`) quando faltarem em `Farewell`, conferir as seis no menu e testar uma em partida. Para quem instala do zero, decidir como distribuir os modelos, que não estão no git nem no zip M1.
9. Imagem melhor em resolução nativa (pedido do usuário: quer algo como FSR 4 Native AA, qualidade e não desempenho; FSR 1 recusado). O jogo é x86 e as DLLs do FSR 4 e do XeSS são x64. Caminho proposto: renderizar acima da nativa e reduzir, mais antialiasing temporal com jitter e vetores de movimento da Unity 5.4 (a reprojeção atual só segue a câmera e deixa rastro em objetos animados). FSR 4 só com um processo x64 auxiliar, que também precisaria de jitter e vetores.
