# Port launcher

[English](../README.md) | **Português (Brasil)**

Um launcher para todos os recompiladores: adicione a pasta com seus discos, escolha um jogo, recompile e jogue.
Ele é usado pelo [PS2Recomp](https://github.com/batatinhafcbatatinha-pixel/PS2Recomp),
[PSPRecomp](https://github.com/batatinhafcbatatinha-pixel/PSPRecomp),
[xboxrecomp](https://github.com/batatinhafcbatatinha-pixel/xboxrecomp),
[rexglue-ports](https://github.com/batatinhafcbatatinha-pixel/rexglue-ports) (Xbox 360) e
[AnyPS5](https://github.com/batatinhafcbatatinha-pixel/AnyPS5).
Nada de nenhum jogo está neste repositório nem nas suas releases: o jogo sempre vem do seu próprio disco ou dump.

## Download

| Sistema | Arquivo |
| --- | --- |
| Windows | [`Launcher.exe`](https://github.com/batatinhafcbatatinha-pixel/port-installer/releases/latest/download/Launcher.exe) |
| Linux x86-64 | [`Launcher-linux-x64.AppImage`](https://github.com/batatinhafcbatatinha-pixel/port-installer/releases/latest/download/Launcher-linux-x64.AppImage) ou [`.tar.gz`](https://github.com/batatinhafcbatatinha-pixel/port-installer/releases/latest/download/Launcher-linux-x64.tar.gz) |
| macOS 11+ | [`Launcher-macos.zip`](https://github.com/batatinhafcbatatinha-pixel/port-installer/releases/latest/download/Launcher-macos.zip) |

O ZIP de release de cada recompilador também traz o `Launcher.exe` na raiz.

## Uso

1. Adicione uma pasta de jogos com suas imagens `.iso`, discos extraídos ou dumps. O console e o jogo são
   reconhecidos automaticamente; se faltar um recompilador, o launcher oferece o download.
2. Recompilação: copia e confere os arquivos do jogo, depois traduz e compila o jogo (de uma a várias horas na
   primeira vez; as etapas já concluídas são puladas nas vezes seguintes).
3. Jogue. A aba de configurações de PC tem resolução, taxa de quadros, gráficos e controles.

**Patches e cheats** (menu Jogo) vêm dos repositórios das comunidades de emuladores ou de qualquer repositório do
GitHub que você adicionar. **Atualizações** (menu Atualizações): *Stable* ou *Nightly*.

No Linux, use `chmod +x` no AppImage e execute. No macOS, mova o **Port Launcher.app** para Aplicativos e abra na
primeira vez com Control-clique > **Abrir** (ele não é notarizado). Hoje só os jogos do PS2Recomp compilam no Linux
e no macOS; os outros recompiladores funcionam apenas no Windows.

## Mais

Como funciona, estrutura de arquivos, build e testes: [docs/DEVELOPING.md](DEVELOPING.md).

## Aviso legal

Use apenas jogos que você possui e extraiu você mesmo do seu próprio console ou disco. Este projeto não inclui,
não linka nem explica como obter chaves, firmware, ferramentas de descriptografia ou de dump, jailbreaks ou
arquivos de jogos, e não contorna nenhuma proteção. Sem afiliação nem endosso da Sony Interactive Entertainment,
da Microsoft ou de qualquer publisher de jogos; todas as marcas pertencem aos seus donos.
