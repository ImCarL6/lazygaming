# Arquitetura do produto

O projeto existente foi preservado: o auxiliar Windows continua sendo o ponto de composição e `tv/` continua sendo a mesma interface empacotada para Tizen e servida ao WebView2. Não há cópias diferentes da biblioteca/menu para PC e TV.

```mermaid
flowchart LR
    Samsung[Controle Samsung] --> UI[Interface compartilhada em tv/]
    DualSense --> HID[Platform.Windows: HID compartilhado]
    HID --> Core[Core: adaptador e política de controles]
    Core --> Host[Host Windows: composição e sessão]
    Host --> UI
    Core --> Mouse[Platform.Windows: saída de mouse]
    UI --> Platform[platform.js e presentation.js]
    Platform --> Tizen[HDMI e compositor Tizen]
    Platform --> PC[WebView2 e DWM Windows]
    UI --> API[API LAN autenticada]
    API --> Host
```

## Fronteiras

- **Core (`net10.0`)** não importa WinForms, HID, WebView2, P/Invoke ou ASP.NET. Recebe tempo monotônico, sessão e foco como dados; devolve comandos sem executá-los. `IControllerAdapter` converte bytes em `ControllerState`. `ControllerProcessor` decide repetição, atalhos e gestos; `MenuNavigationGate`/`ControllerNeutralState` preservam foco e soltura estável.
- **Platform.Windows (`net10.0-windows`)** implementa `IControllerSource`, `IControllerConnection` e `IMouseOutput`. `DualSenseHid` abre leitura compartilhada, sem escrita/modificação de modo. `WindowsMouseOutput` executa somente os tipos de ação conhecidos. O projeto depende apenas do Core.
- **Host** faz composição das dependências, recuperação da leitura após 2 s sem relatório e encaminhamento exclusivo à página atual. API, catálogo, processos, áudio, telas e composição nativa continuam nos serviços existentes. `IGamePlatform`, `IAudioPlatform` e as implementações simuladas preservam testes isolados. A organização de todas essas integrações em assemblies adicionais permanece evolução futura; esta revisão separa fisicamente o subsistema de controles.
- **Interface (`tv/`)** compartilha biblioteca, seleção sincronizada, autenticação e navegação. `platform.js` encapsula IP da TV, HDMI, lançamento do viewer, informações de apps e limites do painel. `presentation.js` implementa fundo Tizen e PC, com descarte/visibilidade próprios. `stream-policy.js` decide qualidade; `stream.js` gerencia a sessão de vídeo; `stream-engine/` executa o motor sob demanda.

O protocolo de navegação existente é mantido: esquerda 37, cima 38, direita 39, baixo 40, confirmar 13 e voltar 10009, com indicação separada de repetição. Esses números são internos, nunca rótulos da interface.

## Ciclo de vida e segurança

Somente a sessão ativa permite movimento/clique de mouse. Um relatório de término não envia o último clique. Desconexão ou relatório inválido limpa gestos, atalhos, mouse habilitado e autorização de navegação. Reconexão exige nova soltura; não reaproveita um botão mantido da conexão anterior.

No PC, foco real e soltura inicial precedem navegação. Ao devolver ao jogo, o host espera neutralidade por 80 ms, com amostra recente. Isso preserva o DualSense nativo; não bloqueia jogos que leem input em segundo plano.

A TV mantém HMAC, identidade do PC e vínculo de recuperação independente. O painel PC tem cookie loopback/origem exata e bootstrap descartável. Nenhum adapter recebe chave de pareamento ou autorização para comandar processos arbitrários. Encerrar/mover jogos continua revalidando processo/janela; metadados nunca escolhem executável. Snapshot original de telas/áudio continua sendo restaurado depois da sessão. Com live do Streemu no ar (`ffmpeg.exe` filho do `Streemu.exe`, ver `Streemu/LiveGuard.cs`), `LiveAwareEnvironment` adia `Prepare`/`Restore`: monitores e áudio padrão não mudam e o `Restore` pendente roda quando a live termina.

## Atualização automática

`src/StreemuPlay.Host/Update/` tem as peças: `UpdateChecker` (consulta a última release estável de um endereço HTTPS fixo; redirecionamento só para uma lista fixa de hosts do GitHub, com tempo e tamanho limitados e ETag), `UpdatePackage` (download para arquivo temporário, conferência de tamanho e SHA-256, extração com lista de permissão de caminhos, sem `..`, caminho absoluto, ADS ou link, e reconferência de hash e `release.json` logo antes de executar), `UpdateGate` (as travas de ociosidade) e `UpdateService` (orquestra, guarda estado em `%LOCALAPPDATA%\StreemuPlay\updates`, recuo e jitter entre consultas, contagem de falhas por versão). A origem só pode ser trocada por injeção, em teste.

A troca é feita pelo `Instalar-StreemuPlay.ps1` **da versão nova** em `-Update -Quiet -WaitPid`, chamado pelo host via o PowerShell do sistema (caminho absoluto, oculto, argumentos separados); o host sai normalmente e solta o `host.lock`. O instalador: serializa por mutex; desiste sem mudar nada se o programa ainda estiver aberto; valida o pacote; troca só a pasta do programa; reabre com `--startup`; espera `updates/health.json` (escrito pelo host novo ao subir) e escreve `updates/result.json`. Qualquer falha desfaz a troca, inclusive uma queda no meio dela, e reabre a versão anterior; um processo novo ainda vivo nunca é encerrado. O host lê o resultado na abertura seguinte, conta a falha uma vez (desistências sem mudança não contam) e mostra o aviso uma vez.

O interruptor é a preferência `AutoUpdate` (padrão ligada quando o campo não existe; um `false` salvo continua `false`), gravada só por `/api/hub/update`. Todo salvamento de `PcPreferences` passa por `PcPreferenceStore.Update` (leitura, alteração e gravação sob a mesma trava), e o `pc-settings` só aplica os campos enviados (`PcPreferenceMerge`), de modo que um app da TV antigo, que não conhece campos novos, não os restaura ao padrão. Campos desconhecidos de versões mais novas são preservados no arquivo.

## Ponte com o Streemu

Todo o código mora em `src/StreemuPlay.Host/Streemu/`, atrás de `IStreemuBridge` (e `ILiveController` para o ambiente). O contrato (pareamento, canal, comandos) é o da spec 039 do Streemu; o plano é `docs/PLANO-PONTE-STREEMU.md`.

- **Pareamento (Central):** `StreemuPairing` gera pedido e código de 6 dígitos, abre `streemu://conectar?v=1&pedido=<id>` (só por `IStreemuBridge.Abrir`), conecta ao pipe `streemu-controle-<hash>` e espera a resposta da pessoa no Streemu. A chave de 32 bytes fica cifrada com DPAPI (`CurrentUser`) em `%LOCALAPPDATA%\StreemuPlay\streemu-ponte.dat` (`StreemuKeys`); nunca em log, `settings.json` ou texto de erro. `desconectado` do Streemu apaga a chave daqui. Endpoints `/api/hub/streemu*` (cookie do hub) alimentam a seção Streemu de `hub.html`.
- **Canal (`StreemuLink`):** fica conectado enquanto houver chave, reconecta sozinho com espera curta que dobra até um teto, e assina e confere cada linha (HMAC-SHA256, `seq` crescente, `id`, direção) como o servidor do Streemu (`StreemuWire`). Mensagem que não passa na conferência é descartada e contada. Sabe se há live e de quem (`live-comecou`/`live-terminou`/`estado`). Erros viram texto curto em `StreemuMessages`.
- **Convivência com a live:** `LiveGuard` usa o canal quando está de pé e só cai para o `ffmpeg.exe` filho do Streemu se o canal estiver fora. `LiveAwareEnvironment` adia `Prepare`/`Restore` com live no ar; ao fechar o jogo com live iniciada pelo launcher manda `parar`, espera `live-terminou` (até 5 s) e só então faz o `Restore`, com horários no log de diagnóstico.
- **Transmitir pela TV e pela janela do PC:** `StreemuCast` (`/api/streemu`, `/preparar`, `/capacidades`, `/transmitir`, `/encerrar`, com a mesma autenticação dos outros endpoints da TV e do painel). O pid do jogo vem de `GameService.RunningPid()` (processo único que o launcher acompanha), nunca do corpo do pedido. Streemu fechado: `preparar` abre `streemu://ponte` e espera o canal até 30 s. A interface (`tv/app.js`, bloco "Streemu (P5)") oferece as opções que `capacidades` devolve e só aparece com ponte, pareamento e jogo identificado.

## Nomes e migração

O nome visível é "Streemu Play" e o técnico é `StreemuPlay`. O host concentra o nome anterior (LazyGaming) em `LegacyNames.cs` e o usa só para reconhecer e migrar: `AppPaths` devolve a pasta de dados e, antes do primeiro uso, `DataMigration` leva `%LOCALAPPDATA%\LazyGaming` para `%LOCALAPPDATA%\StreemuPlay` (atômica, retomável, recusada com o host antigo aberto); `LegacyIntegration` converte iniciar com o Windows, atalhos, protocolo e Aplicativos; `WireHeaders` aceita `X-SP-*` e `X-LG-*` (um prefixo por vez). A TV tem `tv/storage-migration.js`. O instalador (`Instalar-StreemuPlay.ps1`) faz o mesmo para o Windows e remove a instalação antiga. O app da TV tem id e origem novos e não herda o armazenamento do antigo. Exceção: entropia DPAPI da ponte. Ver `docs/MIGRACAO-STREEMUPLAY.md`.

## Entregáveis e limites

`Publicar-PC.ps1` produz executável e interface em pasta de preparação. `Empacotar-TV.ps1` prepara a mesma interface e pode assinar usando perfil local explicitamente indicado. Build, staging, assinatura, instalação e aceite físico são etapas separadas. CI não opera a TV, não altera monitores e não inicia jogos reais. Este código não foi certificado para a loja Samsung nem validado em todos os modelos de TV/gamepad/jogo.
