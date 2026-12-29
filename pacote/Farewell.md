# Farewell: movimento, armas e replay

Abra MODS no menu principal ou no ESC e confira se os módulos do Farewell estão ativos. Na partida, Insert abre o menu. O Modo Foto usa F12 por padrão e a tecla pode ser trocada nas configurações.

## Perfis

Copie o anims.ini de uma skin para a pasta da nova skin ao lado de weights.txt. Troque de skin e volte para recarregar. Não é preciso recompilar. O `install-m1.ps1` copia o anims.ini do pacote só para skins que já têm pasta em `rwby-ge_Data\Farewell\Skins` e não sobrescreve um arquivo existente. Use ponto decimal e graus de −120 a 120. Cada linha traz pelo menos duas poses igualmente espaçadas no tempo normalizado do clipe. Separe as poses com | e os seis ângulos com vírgulas.

Na ordem, os canais controlam inclinação e torção do peito, inclinação lateral da cabeça, elevação do braço esquerdo e direito e flexão dos cotovelos.

```ini
Idle=0,0,0,8,8,12|4,-6,9,16,8,20|0,0,0,8,8,12
```

Idle e Move repetem. Dodge, Attack e Victory terminam na última pose. Air e Special são opcionais. Special usa Attack quando ausente. O script blender/farewell_motion.py gera os seis arquivos do pacote com Blender 5.3. Aplique ajustes manuais depois de regenerar.

## Teste solo

1. Em cada personagem, observe no Provador o perfil e o estado. Compare repouso, corrida, esquiva, ataque, especial, vitória e guarda com menos de 25% de aura.
2. Em Skins → Armeiro escolha a espada. Ajuste mão, posição, rotação e escala. Salve, mude de personagem e volte. Confira também a restauração da arma original. O encaixe é independente por par de skin e personagem. Os ajustes antigos servem como base.
3. Ruby usa proteção dos dois braços no ataque. Confira o cabo nos golpes pesados. Weiss protege apenas a mão escolhida. Confira a ponta nas estocadas. Blake e Yang usam a opção dinâmica, que preserva a animação dos dois braços durante o ataque. Confira golpes alternados e a volta das armas originais. A espada é presa a uma mão, sem IK da mão secundária.
4. Em Tung e Tung Angelical, a variante sem taco deve entrar com a espada. Em Ruby com Labubu, esquive e abra o replay imediatamente. Percorra os cinco segundos, alterne VFX e gire a câmera. Confira ausência de corpo original e magenta. Saia com a tecla do Modo Foto (F12 por padrão) e confira o retorno dos controles.
5. Ajuste intensidade e duração das fitas no menu de esquiva. Elas devem desaparecer ao entrar na foto.

