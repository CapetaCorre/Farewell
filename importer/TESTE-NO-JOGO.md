# Teste automático do importador no jogo (etapa 1)

Roteiro para um agente rodar do começo ao fim no PC do jogo, com o dono do PC longe. Não pare para perguntar. O que não der para fazer entra no relatório como "não testado", com o motivo, e o roteiro segue.

## Caminhos

| O quê | Onde |
|---|---|
| Jogo (`GAME`) | `D:\SteamLibrary\steamapps\common\RWBY_GE` |
| Skins | `GAME\rwby-ge_Data\Farewell\Skins` |
| Configuração | `GAME\rwby-ge_Data\Farewell_Config.ini` |
| Registro do jogo | `GAME\rwby-ge_Data\output_log.txt` |
| Backup do mod | `GAME\rwby-ge_Data\Farewell\Backup\farewell-antes-do-importador.dll` |
| Clone de teste (`CLONE`) | `%TEMP%\fw_check\Farewell`, branch `claude/project-thread-1pg1az` |
| Resultado (`OUT`) | `%TEMP%\fw_check\resultado\<data-hora>` |

## Pode fazer sem perguntar

- Ler as pastas do jogo, `D:\RWBY mods` e procurar os modelos citados abaixo na pasta Downloads.
- Criar arquivos em `%TEMP%\fw_check`.
- Instalar skins novas com nome começando em `Teste_`.
- Trocar `SkinEnabled`, `ActiveSkin`, `SkinPerCharacter` e `SkinRandomPerMatch` na configuração, com cópia antes e restauração no fim.
- Abrir e fechar o jogo, jogar **solo e offline** e tirar prints da janela dele.

## Não pode

- Entrar em sala online, comprar algo ou mexer na conta Steam.
- Apagar ou trocar skins que já existem, saves, o backup do mod, `Assembly-CSharp.dll` ou o loader.
- Alterar `D:\RWBY mods`, fazer commit ou push.
- Fechar programas que o roteiro não abriu, desbloquear a tela, digitar senha, mudar configurações do Windows, do antivírus ou de permissões do agente.
- Contornar uma permissão negada. Se um comando for negado, pule o passo, anote e continue.

## 1. Preparar

1. Se `rwby-ge` já estiver aberto, alguém pode estar jogando: não feche. Faça só os passos 2 e 3 e relate.
2. Confira se há uma sessão do Windows aberta e desbloqueada. Com a tela bloqueada, faça os passos 2 e 3, pule 4 a 6 e relate.
3. Crie `OUT`. Copie para lá `Farewell_Config.ini`, `output_log.txt` e os saves que encontrar (só copiar). Anote o SHA-256 do `Plugins\farewell.dll`. O esperado é `CB2D60F245D169AAEB723EE42053AB8E88916C1858EA048A4DFD05B17C29A24E`. Se for outro, não troque: relate e pare os testes em jogo.

## 2. Obter o importador

1. No `CLONE`, rode `git pull --ff-only`.
2. Se `dotnet --list-sdks` mostrar o SDK 10, use-o. Senão, baixe `https://dot.net/v1/dotnet-install.ps1` e rode com `-Channel 10.0 -InstallDir "$env:TEMP\fw_check\dotnet" -NoPath`. Isso não pede administrador nem altera o Windows.
3. Compile com `importer\build-importer.ps1` (leia o script antes; com o SDK temporário, ponha a pasta dele no `PATH` só desse processo).
4. Se já houver um `FarewellImporter.exe` em Downloads com SHA-256 `18e0bc8f2a23a04120bcc3b1a5d9c07b6e4bf549e137ffd0ff8f5632918c641b`, pode usá-lo e pular a compilação.

## 3. Importar os modelos

Procure em `D:\RWBY mods` e em Downloads: `riven.glb`, `hatsune_miku.glb`, `labubu__red_bull_3d.glb`, `tung_tung_tung_sahur.glb` e outros `.glb`, `.gltf`, `.vrm`, `.fbx` ou `.pmx` de personagem. Use até 10. Não baixe modelos: os sites pedem login.

Para cada um:

```
FarewellImporter.exe "<modelo>" --install --game "<GAME>" --name "Teste_<nome>"
```

O programa é de janela, então use `Start-Process -Wait -PassThru` com a saída redirecionada para `OUT`. Guarde a saída, o código de saída, o tempo e o tamanho da pasta criada. Nunca use `--replace`. Um erro em um modelo não interrompe os outros.

Se não houver nenhum modelo, relate isso e siga só com a skin antiga no passo 4.

## 4. Testar no jogo

Repita para cada skin `Teste_` e para **uma skin antiga** (pasta com `.obj`):

1. Com o jogo fechado, grave na configuração `SkinEnabled=True`, `ActiveSkin=<nome da pasta>`, `SkinPerCharacter=False` e `SkinRandomPerMatch=False`.
2. Abra o jogo pela Steam (`steam://rungameid/<appid>`, com o appid lido do `appmanifest` da pasta `steamapps`). Espere o menu, até 3 minutos.
3. Entre em uma partida solo. Mande teclado e mouse só com a janela do jogo em primeiro plano, e confira por print antes de cada clique.
4. Abra `Insert` > Skins e tire um print da mensagem de estado. Feche o menu.
5. Tire prints parado, correndo, pulando, atacando e de frente e de costas. O modo foto (`F12`) ajuda no enquadramento.
6. Aperte `F8` uma vez, espere 8 segundos e guarde o resultado (FPS e memória).
7. Copie o `output_log.txt` para `OUT\<skin>` e feche o jogo pela janela. Só encerre o processo que você abriu, e só se ele não responder por 1 minuto.

Pare os testes em jogo se ele travar ou fechar sozinho em duas skins seguidas. Se a tela bloquear ou alguém usar o PC, pare de mandar teclas e vá ao passo 6.

## 5. O que conferir

Olhe cada print. Marque **ok**, **falhou** ou **não testado**, sem deduzir:

- A skin aparece, de pé, na altura certa e virada para a frente.
- Braços, pernas e cabeça acompanham as animações, sem partes esticadas.
- A textura está certa, sem inversão, e sem faces faltando.
- Cabelo e transparências estão certos, sem quadrados pretos ou opacos.
- A arma aparece na mão.
- O registro não tem `Exception`, `[Farewell]` com aviso ou erro de shader novo em relação à cópia do passo 1.
- A skin antiga continua igual.
- Memória e FPS do `F8`, novo contra antigo, quando for o mesmo modelo.

## 6. Restaurar, sempre

1. Feche o jogo, se foi o roteiro que abriu.
2. Devolva a cópia do `Farewell_Config.ini` e confira o SHA-256.
3. Deixe o `farewell.dll` de teste e as skins `Teste_` instalados. **Exceção:** se o jogo não abrir ou travar com a skin antiga, copie o backup por cima de `Plugins\farewell.dll`, confira o SHA-256 e relate.

## 7. Relatório

Grave `OUT\relatorio.md` com uma tabela (modelo, formato, importou, ossos, tempo, tamanho, resultado de cada item do passo 5), os erros literais do registro, o que não foi testado e por quê, e o que ficou alterado no PC.
