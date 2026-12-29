# Farewell: retomada de 29/12/2026 (segunda sessão)

Branch de teste `dev/experimental`, sobre o checkpoint `c43fe68`. Nada desta sessão foi testado em jogo. Não é uma release validada.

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

## Pendências

1. Teste em jogo, o mesmo da sessão anterior: abrir Mods, entrar e voltar em cada um dos quatro painéis duas vezes, com teclado e com controle. Conferir se os comandos voltam ao fechar, se o foco retorna e se os atalhos ficam bloqueados só com o painel aberto.
2. Conferir no `output_log.txt` as linhas da ponte (loader escolhido, `ApiVersion`, painéis registrados N/4).
3. Crash Guard: se o próprio `farewell.dll` falhar ao iniciar, nada é desativado sozinho e o aviso ainda diz "Mod suspeito desativado: farewell". `DisableVisualInConfig` continua sem uso. Ficou de fora por não ser possível testar.
4. Ficaram para depois do teste em jogo: navegação explícita do uGUI, ajuste de valores pelo direcional do controle, fechar o menu Insert pelo controle, pausa no solo com painel nativo aberto.
5. `install-loader.ps1` é o caminho antigo e não copia o Harmony. Usar `install-m1.ps1`. Não rodar os dois na mesma instalação.
6. Os textos originais das licenças já estão em `licenses\` e entram no zip do `install-m1.ps1` (mudança ainda não executada no Windows). Falta resolver a seção "Pendências de licença" do `THIRD-PARTY-NOTICES.md`.
