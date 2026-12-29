# Farewell — retomada de 29/12/2026

Branch de teste `dev/experimental`, base `0c1aef0` (v1.3.3-beta). Este checkpoint reúne as alterações locais pendentes. Não é uma release validada em jogo.

## Onde o Antigravity parou

A sessão “Fixing Mod Menu Bugs And Separation” terminou durante a separação das configurações por mod. Às 16h22 foram editados os painéis nativos e às 16h23 o loader e a ponte. As DLLs locais ainda eram das 16h14. A compilação deste checkpoint inclui as edições finais.

## Como seguir o fluxo

1. Em `src/Luz.cs`, a inicialização chama `NativeModConfigPanels.RegisterAll()`.
2. Em `src/NativeModConfigPanels.cs`, os IDs graphics, skins, solo e coop registram seus próprios criadores de painel. Gráficos usa `NativeGraphicsMenu.CreatePanel`.
3. `src/FarewellLoaderBridge.cs` procura `RegisterModConfigPanel` por reflexão em `loader/FarewellLoader.cs`. Se faltar uma configuração, conferir a ordem de inicialização e se as duas DLLs instaladas são do mesmo build.

Também ficaram no conjunto local o bootstrap Doorstop, dependências Harmony, instalador M1 e mudanças de entrada, controles, rede, gráficos, texturas e shader. O histórico disponível não permite atribuir todas à última sessão.

## Validação e próxima sessão

- Compilação das três DLLs concluída com `./build.ps1 -Game 'D:\SteamLibrary\steamapps\common\RWBY_GE'` usando os assemblies locais do jogo. O instalador não foi executado nesta verificação.
- Aviso CS0649 em `src/NativeModConfigPanels.cs:576`. O campo `OptRow.Checked` nunca recebe valor. Conferir se a seleção visual usa esse campo antes de alterar a lógica.
- Primeiro teste pendente em jogo — abrir Mods, entrar e voltar em cada um dos quatro painéis duas vezes. Conferir se volta à lista certa, se o foco retorna e se os comandos de gameplay ficam bloqueados somente enquanto o menu está aberto.
- Alterar uma opção por painel e reabrir para conferir o estado. Repetir com teclado e controle. Registrar falhas e logs antes de promover para main.
