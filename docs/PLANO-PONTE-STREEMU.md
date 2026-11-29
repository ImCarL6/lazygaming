# Plano — Ponte com o Streemu (transmitir o jogo sem levantar)

> Estado: **rascunho (2026-11-28)**. Lado do launcher da spec 039 do Streemu (`docs/specs/039-ponte-com-o-launcher.md` no repositório `Streemu/streemu-dev`, PR #461). **A spec manda**: o contrato (pareamento, canal, comandos) é definido lá; este plano só diz como o launcher o cumpre. Não comece P3 em diante antes de a spec estar aprovada.

## Princípios

- **O launcher se adapta ao Streemu, nunca o contrário.** Opções de FPS, som e privacidade vêm de `capacidades`; nada fixo no código do launcher.
- **Os dois continuam independentes.** Sem Streemu instalado ou sem pareamento, nada da ponte aparece e nada do launcher muda.
- **Isolamento:** todo código da ponte fica num lugar só (`src/StreemuPlay.Host/Streemu/`), atrás de uma interface pequena (`IStreemuBridge`). O resto do launcher só conhece `Disponivel`, `Pareado`, `EstadoLive`, `Transmitir(...)`, `Encerrar()` e o evento `LiveMudou`. Trocar o transporte ou a versão do contrato mexe só nessa pasta.
- **Tela e áudio do PC são do Streemu enquanto a live estiver no ar.**

## Etapas

### P1. Detecção (sem contrato, pode começar já)

- [x] `StreemuInstalado`: lê `HKCU\Software\Classes\streemu\shell\open\command`; existe = instalado. (`Streemu/StreemuBridge.cs`, `Instalado`.)
- [x] `StreemuAberto`: o pipe `streemu-controle-<hash>` existe (mesmo hash por usuário do Streemu: 12 hex do SHA-256 de `DOMÍNIO\usuário`; conferir a fórmula no `AppLink.cs` antes). **Diferente do plano:** o pipe de controle ainda não existe no Streemu, então `Aberto` vale se existir o pipe da instância única (`streemu-<hash>`), o de controle ou o mutex `Local\streemu-<hash>`. Pipes são só listados em `\\.\pipe\`, nunca abertos (conectar faria o Streemu trazer a janela para a frente). Fórmula em `Streemu/StreemuNames.cs`, conferida com `SingleInstance.BaseName` (`Util/AppLink.cs` do Streemu); não honra `STREEMU_INSTANCE` (variável de teste do Streemu).
- [x] Abrir o Streemu **só** por `Process.Start(new ProcessStartInfo("streemu://...") { UseShellExecute = true })`. Nunca pelo caminho do exe (fecharia a instância aberta). (`IStreemuBridge.Abrir(uri)` recusa o que não começa com `streemu://`.)
- Teste: `tests/Host.Tests/StreemuBridgeTests.cs` com registro, pipes e mutex falsos. Feito.

### P2. Convivência com a live (sem contrato, pode começar já)

Corrige o risco de captura mesmo antes da ponte, inclusive para quem inicia a live pelo próprio Streemu.

- [x] `LiveGuard` (estado "há live no ar"): na v1 do contrato vem de `estado`/avisos; antes disso, aproximado pelo processo `ffmpeg.exe` filho do `Streemu.exe`. (`Streemu/LiveGuard.cs`; pai via Toolhelp, sem WMI; leitura a cada 2 s. O fim da live só vale depois de 3 leituras sem ffmpeg, porque o Streemu reinicia o ffmpeg ao reconectar; Streemu fechado encerra na hora.)
- [x] Com a live no ar, `environment.Prepare(mode)` e `environment.Restore()` (Games.cs ~321, 344, 356, 378) **não** chamam `SetDisplayConfig` nem `SetDefaultEndpoint`. O `Restore` fica pendente e roda quando a live terminar. **Diferente do plano:** em vez de editar `Games.cs`, o `IGameEnvironment` é envolvido por `Streemu/LiveAwareEnvironment.cs` (ligado em `Program.cs`, só fora do modo de teste). Além de `Prepare`/`Restore`, durante a live o `Tick` (laço de áudio) é ignorado e `ManualAudio`/`SetMonitors` com sessão ativa são recusados com mensagem. Um `Prepare` durante a live cancela o `Restore` pendente. As decisões vão para o log de diagnóstico (`streemu`/`adiado-por-live`) com horário.
- [x] Ao fechar o jogo com live do launcher: `Encerrar()` → esperar `live-terminou` (até 5 s) → `Restore()`. Ordem registrada no log com horário. (`LiveAwareEnvironment` + `ILiveController`; feito em P4.)
- [x] ~~Janelas pretas fora da captura~~ **Descartado (2026-11-28):** `GlassWindow` é a própria janela do launcher e o Sunshine precisa capturá-la para o Moonlight mostrar o menu na TV; `WDA_EXCLUDEFROMCAPTURE` quebraria isso. E não é preciso: a live iniciada pelo launcher captura **a janela do jogo** (gfxcapture por janela), onde janelas por cima não entram. Só uma live de **tela inteira** iniciada no Streemu veria o menu, e isso é o esperado.
- [x] `GameDisplaySettings.Prepare` continua só antes de abrir o jogo (já é assim); não reaplicar com live no ar. (Não alterado.)
- Teste: unitário do `LiveGuard` e do adiamento do `Restore` feitos (`StreemuBridgeTests.cs`); **teste manual** com o Streemu transmitindo e o jogo fechando continua pendente (P6). O item "Ao fechar o jogo com live do launcher: `Encerrar()`" depende do canal e fica para P4.

### P3. Pareamento (depende da spec aprovada)

- [x] Central (PcHub): seção **Streemu** com "Conectar ao Streemu" / "Conectado · Desconectar" (e "Streemu não instalado"). `PcHub.StreemuSnapshot` + `/api/hub/streemu*` + `tv/hub.html`/`hub.js`; teste `tests/hub-streemu.mjs`.
- [x] Gera pedido + código de 6 dígitos, abre `streemu://conectar?v=1&pedido=<id>`, mostra o código na Central e espera no canal.
- [x] Guarda a chave com DPAPI (`ProtectedData`, `CurrentUser`) em `%LOCALAPPDATA%\StreemuPlay\streemu-ponte.dat` (a pasta foi renomeada de `LazyGaming` para `StreemuPlay` com migração; ver `docs/MIGRACAO-STREEMUPLAY.md`). Nunca em log nem no `settings.json`.
- [x] `desconectado` vindo do Streemu (aviso no canal ou "não pareado" no desafio) apaga a chave local; o `nome` enviado no pedido é só apelido ("Streemu Play") e nada depende dele.

### P4. Canal e comandos (depende da spec aprovada)

- [x] Cliente do pipe com desafio, `seq`, `id` e HMAC-SHA256 conforme a spec 4.2. Reconecta sozinho se o Streemu reiniciar.
- [x] `capacidades` ao abrir a tela de transmitir; `estado` ao conectar; escuta `live-comecou` / `live-terminou`.
- [x] Erros do Streemu viram texto curto para a TV (motivo + próxima ação).
- Teste: servidor falso do Streemu em `tests/Host.Tests` cobrindo `mac` errado, versão desconhecida e queda do pipe.

### P5. Interface da TV (depende de P4)

- [x] Depois que o jogo abre: botão **Transmitir** (só com `Pareado`, sem live e com um processo de jogo que o launcher acompanha). Com live do launcher: **Encerrar live** e selo "Ao vivo no Streemu". Com live iniciada no Streemu: só o selo.
- [x] Tela de transmitir navegável pelo controle: FPS, som, quem vê (D1 da spec), com as últimas escolhas marcadas; **Confirmar** / **Voltar**.
- [x] Streemu fechado (D3): abrir por `streemu://ponte` (sobe na bandeja, sem janela, sem tirar o foco do jogo) e esperar o canal até 30 s, com "Abrindo o Streemu…"; sem resposta, "Abra o Streemu no PC".
- [x] Mesmo fluxo na janela do PC (WebView2), que usa a mesma UI de `tv/`.
- Teste: `tests/streemu-ui.mjs` (estados da dock, tela de transmitir, abrindo/sem resposta, erros) e `tests/Host.Tests/StreemuCastTests.cs` (endpoints e pid da sessão). A parte visual (foco com controle, WebView2) **não foi vista numa TV nem na janela do PC**: fica para o P6.

### Diferente do plano (P3 a P5)

- **Desconectar é só local.** O canal não tem comando para o launcher desfazer o pareamento no Streemu; "Desconectar" apaga a chave daqui e o Streemu mantém o pareamento até alguém desconectar por lá ou conectar de novo (o pedido novo substitui o anterior, D5).
- **A ponte do Streemu vem desligada** (`STREEMU_PONTE=1` até o Streemu liberar). Sem pipe de controle o launcher mostra "Abra o Streemu... atualizado"; o launcher não abre o pipe só para detectar (isso trazia a janela do Streemu).
- **`nome` é apelido.** O Streemu confere o launcher pelo caminho do exe; nada aqui usa o nome para decidir.
- **Privacidade, FPS e som** vêm só de `capacidades`; a TV lembra a última privacidade escolhida (por ser a única que o Streemu não devolve). Hoje o Streemu oferece só "aberta".
- **O pid vem da sessão de jogo do launcher** (`GameService.RunningPid`: um único processo identificado, o mesmo que o launcher usa para fechar e restaurar), nunca da interface. Jogo sem processo identificado (aberto por `steam://` ou emulador que ainda não apareceu como processo) ou com mais de uma instância: a TV **não oferece Transmitir** até haver um. Falta medir quais jogos reais caem aqui.
- **D3** abre `streemu://ponte` pelo `IStreemuBridge.Abrir`; o `streemu://` puro traria a janela para a frente.
- **Nome do launcher na interface:** neste branch não existe constante de marca (`Brand`/`SPBrand`); os textos novos da TV só dizem "Streemu", e o apelido "Streemu Play" fica em `StreemuWire.LauncherName` (C#). Quando a constante chegar, trocar ali.

### P6. Teste de campo

- [ ] Jogo na TV → Transmitir → um amigo assiste → fechar o jogo. Conferir no log do launcher e no do Streemu que o `parar` veio **antes** da troca de tela e de áudio.
- [ ] Repetir com HDMI e com Moonlight, e com o Streemu fechado no começo.

## Fora deste plano (próximos, separados)

- **Release do launcher:** versão num só lugar (`Directory.Build.props`, lida pelo `tv/config.xml` e pelo UserAgent); juntar `Publicar-PC`/`Distribuir-PC`; escolher um iniciador; workflow por tag com zip, instalador e `versao.json`; scripts de jogos (Pokopia) para `scripts/jogos/`; conferir os `.crt`/`.cer` versionados contra o `*.crt` do `.gitignore`.
- **Rebrand:** feito como LazyGaming para StreemuPlay (visível "Streemu Play"): constante de marca, namespaces e executável `StreemuPlay.*`, migração de `%LOCALAPPDATA%\LazyGaming`, integrações do Windows e armazenamento da TV, e a checagem do nome antigo (`tests/nome-antigo.mjs`, a ser ligada ao CI). Pendente: id do app da TV (`LazyGame01.LazyGaming`) por último, pois exige reinstalar na TV; o nome final `streemu-launcher` (`Streemu.Launcher.*`) segue como decisão futura. Ver `docs/MIGRACAO-STREEMUPLAY.md`.
- **Git:** trazer `pc-0.23-amigos` (0.28.x) para a `main` (0.17.0) antes de abrir branches da ponte.
