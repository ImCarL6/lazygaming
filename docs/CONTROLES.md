# Contrato de controles

`IControllerAdapter.Decode(ReadOnlySpan<byte>)` devolve `ControllerState` ou `null` para um relatório inválido. O resultado contém botões semânticos, neutralidade de **todos** os controles, botão de microfone opcional, quadro de toque opcional, pressão física do touchpad e atalho de painel. Neutralidade não pode significar apenas “nenhum botão de menu”: deve incluir gatilhos e ambos os analógicos.

`null` em `Microphone`/`Touch` indica capacidade ausente naquele relatório. O adaptador não deve converter padding em coordenadas ou inventar botão solto. `null` no estado inteiro limpa o processador e impede confirmação de soltura.

## Primeiro adaptador: DualSense

| Formato | Relatório | Recursos |
| --- | --- | --- |
| USB | ID 0x01, 64 bytes | Botões, analógicos/gatilhos, microfone e dois pontos de toque. |
| Bluetooth completo | ID 0x31, pelo menos 78 bytes | Mesmos recursos, offsets próprios. |
| Bluetooth básico | ID 0x01, formato básico, inclusive preenchido até 78 bytes | Navegação e Create+Options; não anuncia microfone/coordenadas. Pressão física é lida quando informada. |

Leitura usa VID Sony 054c / PID DualSense 0ce6, prioriza USB e compartilha o dispositivo com jogos. Desde0.21.1, solicita Bluetooth completo automaticamente após um relatório básico válido, sem instalar driver/controle virtual. Outros modelos/PIDs Sony ainda precisam de adaptador e validação próprios; XInput/Switch Pro estão descritos na revisão PC abaixo.

## Política compartilhada

- Direções repetem após 300 ms e depois a cada 140 ms. Confirmar/voltar não repetem enquanto mantidos.
- Create+Options por 1 s ou dois toques curtos no microfone alternam painel. Toque curto tem no máximo 300 ms; intervalo entre solturas até 400 ms. Hold do microfone não vira duplo toque.
- Microfone por 1,5 s alterna mouse apenas durante sessão. Touchpad produz deltas relativos; troca de identificador ou salto grande não desloca o ponteiro.
- Pressão física gera clique esquerdo; dois dedos com pressão geram direito. Toque leve não clica. Cliques mantidos não repetem.
- Menu depende de foco e soltura. Sessão inativa desabilita mouse antes de avaliar cliques. Reset/reconexão elimina estado anterior.

## Adicionar outro controle

1. Implemente `IControllerAdapter` sem chamadas de plataforma. Use `ControllerButtons.Confirm/Back`, sem trazer nomes específicos do fabricante para a política.
2. Adicione sua descoberta/abertura a uma implementação de `IControllerSource`. A conexão expõe `Input`, `ReportLength` e `Adapter`; o consumidor não deve supor DualSense.
3. Injete a fonte no último parâmetro `source` de `TouchpadMouse` no ponto de composição do Host. A saída de mouse também é injetável com `IMouseOutput`.
4. Teste relatórios válidos, inválidos/truncados, capacidades ausentes, botão mantido, perda de foco, desconexão e neutralidade completa. `tests/Core.Tests` inclui um segundo adaptador artificial como prova do contrato, sem afirmar suporte a outro hardware.
5. Valide fisicamente USB/Bluetooth e convivência com jogos antes de anunciar suporte. Controle sem microfone/touchpad conserva navegação; uma combinação de abertura deve ser explicitamente mapeada pelo adaptador.

O controle Samsung entra pelo evento de teclado do Tizen e usa a mesma navegação da interface. O adaptador HID Windows não é executado na TV.

## PC 0.18: XInput, atalhos e ponteiro

`ControllerState` acrescenta botões físicos normalizados e eixos direitos. `XInputConnection` consulta o primeiro slot conectado a cada 16 ms via XInput 1.4; mantém esse slot até desconectar. `XInputAdapter` usa o layout de 12 bytes de XINPUT_GAMEPAD, sem interpretar relatórios HID como Xbox. `SwitchProAdapter` lê somente relatórios completos 0x30 do Pro original (057e/2009), sem escrever no dispositivo/inicializar USB/calibrar sticks. É experimental e Joy-Con não está implementado.

As fontes podem ser selecionadas na Central. Automático prioriza DualSense, primeiro XInput, Switch Pro. Apenas uma conexão alimenta o processador. Trocar fonte/opções limpa atalhos e mouse; reconexão exige soltura antes de atalhos configurados. Neutralidade inclui ambos os sticks/gatilhos/botões.

`ControllerOptions` configura combinações, hold/duplo toque, cliques e inversão confirmar/voltar. Combinações reservam botões de confirmar/voltar para não iniciar jogos ao chamar menu. Atalho que usa microfone substitui seus gestos legados. `StickPointer` usa velocidade por segundo, zona morta radial, curva e resíduos fracionários; pausa longa é limitada a50ms para evitar saltos. Cliques precisam de soltura após ativar mouse. Sem sessão/painel em foco, inválido ou desconexão desativa mouse. Menu mantém proteção por foco/soltura e não isola jogos que leem input em background.

Matriz e fontes do fabricante: [guia PC](PC-PARA-AMIGOS.md). Xbox/8BitDo/Switch são testes de bytes e estado nesta revisão, sem validação física ou promessa de compatibilidade universal.

## PC 0.21: gravação e padrões

`ShortcutCapture` exige neutralidade inicial por80ms, observa botões suportados durante até15s e reconhece combinação com hold de500–3000ms ou dois toques curtos. Desconexão exige nova soltura; timeout/cancelamento não salvam um gesto. Relatórios da gravação não disparam o launcher ou mouse. Captura exclusiva autenticada pela Central, recusada durante jogo/sessão; o usuário confirma ao salvar.

0.21.1 também reconhece um único toque curto após aguardar400ms por eventual segundo toque, mantendo o gesto escolhido na UI. No relatório básico, bits2–7 do terceiro byte são contador; somente bits0–1 impedem soltura. Regressão cobre todos os64 valores do contador e amostra real `01807C7F7A08000C00000000`.

Sem personalização, DualSense que efetivamente fornece microfone recebe microfone duplo toque para menu e hold1,5s para mouse. Mesmos botões podem ter gestos distintos; a mesma combinação e gesto para as duas ações é recusada. Bluetooth básico mantém fallback sem inventar capacidades. Opções salvas não são sobrescritas; **Usar padrão** permite escolhê-las explicitamente.

No Bluetooth básico, o handshake nativo tem78bytes, cabeçalho31/00/10, flags de efeitos zeradas eCRC32 deA2+74bytes. Acesso compartilhado leitura/escrita com fallback somente leitura; escrita limitada a500ms e tentativas espaçadas30s. Não altera rumble, LEDs, áudio, mute ou gatilhos. Só habilita capacidades após receber relatório completo0x31. Preferência avançada `DualSenseBluetoothFeatures` permite desativar futuras solicitações; para retornar ao modo básico, reconectar o controle. Implementação original compatível com o protocolo descrito pelo [SDL](https://github.com/libsdl-org/SDL/blob/main/src/joystick/hidapi/SDL_hidapi_ps5.c). Não usa SDL como dependência.

`PcSetup.Effective` calcula fallback para botões de microfone ausentes sem gravar sobre o atalho salvo, restaura-o ao receber capacidades completas e preenche bindings não especificados com padrões do dispositivo. Nintendo detectado ou selecionado usa troca de confirmar/voltar automaticamente; outros usam botão inferior. `ConfirmBackOverride` nullable permite escolha explícita avançada, e mudança de fonte volta ao automático. Nenhum binding de jogo é modificado.

## PC 0.22: volume rápido

Botão superior (△ DualSense, Y XInput, X Switch Pro; `PadButtons.North`) gera a tecla de interface `1001` (`NativeNavigation.VolumeKey`), sem repetição e só com o launcher do PC em foco. Se o botão superior fizer parte de um atalho configurado, o volume rápido não é gerado. Com o volume aberto, setas/analógico (incluindo repetição ao segurar) ajustam ±5 no volume mestre da saída padrão do Windows (`/api/volume`); OK, Voltar ou o botão superior fecham; fecha sozinho após 3,5 s sem uso. O chip no topo mostra o nível e aceita clique. Teclado/controle remoto da TV não usam esse código.

## PC 0.23.1: arrastar pelo touchpad

Sons durante o segurar do mouse foram removidos em 0.23.2 (só chime na troca). Touchpad pressionado com um dedo emite `left-down`/`left-up` (arrastar), com zona morta de 24 unidades antes do primeiro movimento; o host solta o botão em qualquer reset do processador.

## PC: navegação completa pelo controle e teclado virtual (fase 1 do plano de controle)

Estado: implementado e testado de forma automática; **falta teste com controle físico** (ver `docs/HANDOFF.md`). A TV (Samsung) não usa nada desta seção.

### Teclas novas de interface

`NativeNavigation` entrega à interface, além de 37–40 (direções), 13 (confirmar), 10009 (voltar) e 1001 (volume), os códigos abaixo. Todos passam pela mesma fila e pela mesma proteção de foco e soltura.

| Código | Ação | DualSense | Xbox/XInput | Switch Pro | Repete ao segurar |
| --- | --- | --- | --- | --- | --- |
| 1002 | Ação 1 (oeste) | □ | X | Y | sim |
| 1003 | Ombro esquerdo | L1 | LB | L | sim |
| 1004 | Ombro direito | R1 | RB | R | sim |
| 1005 | Gatilho esquerdo | L2 | LT | ZL | não |
| 1006 | Gatilho direito | R2 | RT | ZR | não |
| 1007 | Menu | Options | Menu | + | não |

- Só direções, ação 1 e L1/R1 repetem (300 ms e depois 140 ms). Confirmar, voltar, volume, gatilhos e menu nunca repetem.
- **Botão reservado por atalho não gera tecla.** `reservados = botões do atalho do launcher + botões do atalho do mouse` (e clique esquerdo/direito com o mouse ligado). Como o atalho padrão do launcher é Select+Start, o **Start/Menu (1007) fica reservado por padrão**; o teclado tem a tecla **Concluir** na tela para isso. O mesmo vale para o botão superior (volume).
- Confirmar e voltar já chegam com a troca aplicada (`SwapConfirmBack`); o rodapé das telas usa os símbolos do controle em uso e respeita a troca.
- A fila `ControllerKeys` (32 entradas, `Launcher.cs`) nunca perde confirmar/voltar por causa de repetição: ao encher, descarta a repetição mais antiga; repetição nova é descartada se só houver teclas de ação na fila; tecla de ação nova remove a mais antiga. `Status` informa `dropped`. O long-poll devolve `key=0` ao ser cancelado.

### Pilha de telas e componentes (`tv/ui-stack.js`, `tv/ui-controls.js`)

Carregados sob demanda, **só na janela do PC**, depois que a sessão é aceita (`loadPcUi` em `tv/app.js`). `index.html` não referencia esses arquivos e as listas de pacote da TV (`Empacotar-TV.ps1`, `TvInstaller.cs`, `Verificar-Pacote.py`) não mudam. O PC leva a pasta `tv/` inteira. `tests/ui-package.mjs` garante isso.

- `SPUi` mantém a pilha: a camada de cima recebe a tecla primeiro e **engole tudo** (foco exclusivo); fechar devolve o foco ao item de origem; voltar nunca repete; só o botão superior (1001) passa para o volume, salvo camada que o use (o teclado usa como espaço).
- Componentes: lista (posição por id, para nas bordas, pula desativados, L1/R1 página, L2/R2 início/fim), liga/desliga, ajuste numérico (passo decimal sem erro de ponto flutuante, trava nos limites), confirmação (foco inicial em cancelar), rodapé de botões (todo atalho também é botão clicável).
- Telas antigas continuam como estavam; `handleRemoteNavigation` só consulta a pilha antes de `handleVolumeKey`.

### Teclado virtual (`tv/keyboard.js`, `tv/keyboard.css`)

Aberto por **confirmar com o controle** nos campos marcados com `data-keyboard`: nome do jogo (`#gameName`, modo texto, até 120) e busca da ficha (`#metadataQuery`, modo busca, 2 a 120 caracteres). Mouse e teclado físico continuam editando o campo normalmente. **Não existe modo senha** e nenhum campo de senha usa o teclado.

- Modos: texto, busca, número (3 colunas, mínimo/máximo), várias linhas (tecla Nova linha). Camadas: letras, símbolos (`#+=`, persistente) e acentos (`áãé`, um caractere por vez e volta às letras). Maiúsc.: ciclo desligado, uma letra, travado.
- Botões do controle: confirmar = tecla; voltar (○/B) = sai; **quadrado/X = apagar**; L1/R1 = cursor; L2 = maiúsculas; R2 = símbolos; botão superior = espaço (tratado **antes** do volume); Menu = concluir (se não estiver reservado). Tudo tem tecla na tela, e a edição funciona só com direções, confirmar e voltar (teclas ◀ e ▶ no grid movem o cursor).
- Cursor e limite contam grafemas (`Intl.Segmenter`, com alternativa manual para emoji e letras acentuadas) e o limite é em UTF-16, igual ao servidor. Passar do limite avisa e não insere.
- Voltar com texto alterado pede confirmação de descarte (foco em cancelar); sem alteração, só fecha. Cancelar mantém o valor anterior e o foco volta ao item de origem.
- Teclado físico: caracteres imprimíveis (AltGr incluído), Backspace, Delete, Home/End, Ctrl/Alt+setas movem o cursor, Enter conclui (em várias linhas insere linha; Ctrl+Enter conclui), Esc volta, colar funciona. Teclas mortas e IME são ignoradas pelo teclado virtual.
- Sugestões: o nome do jogo oferece nomes conhecidos; a busca consulta a ficha após 450 ms parado (mínimo 2 caracteres), com bilhete por busca para que **resposta atrasada nunca substitua a última busca**. Escolher um resultado da lista chama `assignMetadata`.
- Nome do jogo: Concluir salva direto (`saveGameName`). Busca: Concluir executa a busca, a menos que um resultado tenha sido escolhido.

### Avisos da Central

Fase 5: a Central interna é a padrão. O atalho **Central do Streemu Play** (`Central-StreemuPlay.cmd`, o do Menu Iniciar e o protocolo `streemuplay-pc`, todos com `--open-hub`), o item **Central de configurações** da bandeja e o duplo clique no ícone mostram a janela do launcher (WebView2) com a Central aberta. O host guarda o pedido (`POST /api/launcher/central`, assinado com a chave local ou chamado pela bandeja; `DesktopLauncher.RequestCentral`) e a página o busca em `GET /api/launcher/command` (só com o cookie da janela do PC; o pedido vale 20 s e é consumido uma vez), ao iniciar e quando o host manda a mensagem `launcher-command`. Sem WebView2 (X7), ou se a janela não abrir, `/api/launcher/central` devolve o endereço da Central web e quem pediu a abre; se a janela abrir mas a Central interna não, a própria página chama `/api/hub/launch`. Um auxiliar de versão anterior recusa a rota nova e `--open-hub` cai na web, como antes.

A Central web continua para recuperação (X8): `--open-hub-web` na linha de comando, **Central no navegador (recuperação)** na bandeja, em **Sistema** na Central do app e em Configurações avançadas > Mais opções (`#advCentral`). Todos avisam que ela exige mouse e teclado. O antigo `#openPcHub` do menu principal saiu em 2026-11-30; o botão **Configurações do PC** (`#openPcSettings`) já abre a Central interna. A Central web mantém o que só existe nela (primeiro uso `#setupPanel`, "Central bloqueada" e "app fechado").

Avisos do plano (2.6), todos com "Fazer depois" e sem contornar nada: instalar o Tizen Studio (UAC do Windows, X1) e criar o certificado Samsung (login numa página do navegador, X2) pedem confirmação no guia da TV; configurar a TV e conectar ao Streemu (X5) já avisavam na Central; pausar e sair (X10) avisam como reabrir. Nada disso passa pelo teclado do app.

### Navegador de pastas e arquivos (fase 2: `tv/file-browser.js`, `tv/file-browser.css`, `FileBrowser.cs`)

Troca o seletor do Windows, que tirava o foco do launcher e deixava quem usa só o controle sem saída. Cobre **Avançado > Adicionar pasta** (L1), **Primeiro uso > Adicionar pasta e Escolher pasta da Steam** (L2) e **Primeiro uso > pasta do Tizen Studio** (L3), todos por `pickPath({ kind, title })` (`tv/app.js`), que carrega o navegador sob demanda como o teclado. A TV não recebe os arquivos novos. A Central web (`hub.js`) segue usando `/api/hub/pick` e o `LocalFilePicker`; ela exige mouse e teclado.

- **Uso:** duas colunas, Locais e a lista. Esquerda/direita trocam de coluna; cima/baixo movem (L1/R1 pulam página, L2/R2 vão ao início e ao fim); **confirmar** abre a pasta ou escolhe o arquivo; **voltar** sobe uma pasta, na raiz do disco vai aos Locais e nos Locais cancela; **Menu** cancela de qualquer ponto; **quadrado/X/Y** escolhe a pasta aberta (só no modo pasta, onde "Usar esta pasta" também é o primeiro item). Todo atalho tem botão no rodapé, e tudo funciona só com direções, confirmar e voltar. Confirmar, voltar, Menu e o atalho de escolha nunca repetem. Enquanto uma leitura está em andamento, confirmar espera e voltar cancela a leitura.
- **Tipos:** `folder`, `executable` (.exe; instalador ou auxiliar conhecido só ganha um aviso, sem bloquear), `image` (.jpg, .jpeg, .png, .webp; prévia só para os três primeiros, depois de 250 ms parado no item), `manifest` (.json) e `content` (.nup ou `main`). As fases 3 a 5 usam os mesmos tipos.
- **Locais:** recentes (até 8), pastas de jogos do launcher, Steam (`steamapps\common`), Downloads, Área de trabalho e os discos fixos ou removíveis prontos. Abre no último local usado para aquele tipo. Recentes e último local ficam só no PC, em `libraryile-browser.json` dentro dos dados do launcher, e "Limpar recentes" apaga tudo. Local que sumiu não aparece.
- **Rotas (`/api/files/*`):** `GET places`; `POST list` (`path`, `kind`, `cursor`; páginas de 200, pastas primeiro, ordem natural, sem itens ocultos ou de sistema), `preview`, `remember` e `recent/clear`. Só a janela do PC entra: a rota confere o cookie `sp-desktop` por conta própria, porque o host também aceita a chave da TV, a chave de comando local e a sessão da Central web, e nenhuma delas pode navegar pelo disco. Pedidos POST exigem a origem exata do launcher; host diferente de `127.0.0.1` é recusado. Listagem e prévia não enfileiram: com os 3 lugares ocupados respondem 429 (`busy`). `remember` tem fila própria e curta, para que uma leitura lenta não faça o recente se perder; se mesmo assim falhar, a escolha vale e a falha vai para o diagnóstico (`file-browser-remember-failed`).
- **Limites de segurança (`FileBrowserPaths.Normalize` e `FileBrowser`):** só `X:\...` em disco fixo ou removível pronto; recusa `\servidor`, `\?\`, `\.\`, fluxos `:`, caracteres de controle, `< > " | ? *`, nomes reservados (CON, NUL, COM1...), nome que termina em espaço ou ponto e texto com mais de 1024 caracteres. Junção ou link vale pelo destino final: destino fora do PC ou ciclo é recusado (na listagem aparece desligado, com o motivo). Cada leitura tem 3 s de prazo e no máximo 3 rodam juntas (a travada segura a vaga até acabar, e a seguinte recebe "ocupado"). Mensagens de erro não trazem o caminho, e o caminho nunca vai para log.
- **Só leitura:** o navegador não lê conteúdo (exceto a miniatura de imagem, com limite de 25 MB e 25 milhões de pixels), não cria, move, apaga nem executa. A única gravação é o arquivo de recentes.
- **Regra comum:** `FileBrowserPaths.Normalize` é a regra que as fases 3 e 4 devem usar de novo ao salvar o que o navegador escolheu (o arquivo pode ter mudado depois da escolha). Hoje `LibrarySettings.Save` já recusa UNC, relativo e raiz de disco, e (fase 3) `LocalGameStore` aplica a mesma regra ao executável, à pasta de trabalho, ao conteúdo, às escolhas e às imagens ao importar, corrigir ou salvar.

### Biblioteca e cadastro de jogos (fase 3: `tv/central*.js`, `tv/central.css`)

Telas dentro do app, só no PC, carregadas sob demanda junto com o teclado e o navegador de arquivos (a TV não recebe nenhum arquivo). Dois botões na seção **Jogos** do menu abrem a mesma tela: **Biblioteca de jogos** e **Adicionar jogo** (`#openLibrary`, `#openAddGame`, em `#pcLibrarySection`, só no PC); logo abaixo fica **Buscar jogos instalados** (`#rescan`, também na TV). Usam as rotas e os corpos da Central web (`/api/hub/*`, `/api/games/{id}/settings`); **nenhuma rota nova**, e nada além dos dados do launcher é gravado.

- **Casca (`central.js`):** duas abas, trocadas por **L1/R1** (e por botões no rodapé). Na biblioteca as páginas da lista ficam nas direções e em L2/R2 (início e fim), porque L1/R1 trocam de aba. Cada tela abre numa pilha (`SPUi`) com foco exclusivo; voltar fecha só a de cima. Voltar com formulário preenchido na aba Adicionar pergunta antes de descartar. Uma operação por vez por tela: confirmar, voltar e o atalho nunca repetem enquanto o botão está preso.
- **Gravação sem repetir:** cada chamada tem prazo próprio (leitura 15 s, busca e ocultar 30 s, importar, corrigir e fundo 60 s). Se o tempo acabar, a tela lê `/api/hub` antes de qualquer coisa: se a mudança já está lá, conta como feita; senão avisa "não deu para confirmar" e **não repete sozinha**.
- **Biblioteca (B1 a B7):** três blocos, cada um com a sua lista e só um com o foco. **Ferramentas** (cartão separado, em linha: Buscar jogo com teclado e resultados locais, Mostrar com todos, precisam de atenção, locais e ocultos, e Buscar jogos instalados; os atalhos Menu e Quadrado aparecem nos botões deles); **jogos** (capa em miniatura, ou a inicial do nome sobre o mesmo degradê do launcher quando não há capa; origem como etiqueta discreta; **Oculto** e **Precisa de atenção** como etiquetas coloridas); e uma linha só, **N itens ignorados**, no lugar do texto cru dos avisos da busca (por exemplo "componente/aplicativo fora da biblioteca de jogos"): confirmar abre a lista em português simples, sem apagar nada. ◀ ▶ andam nas ferramentas; ▲ no primeiro jogo volta a elas e ▼ no último vai à linha dos itens ignorados. A contagem ("3 jogos · 1 precisa de atenção") fica acima. A aba abre com o foco no primeiro jogo. As abas ficam no cabeçalho, ao lado do título, e o rodapé mostra só **Abrir**, **Abas** (L1 e R1 num item só, `pad2` do `Ui.footer`) e **Fechar**. Os tamanhos da Central usam a unidade `--u` (1% da altura da janela, piso de 7 px), então a tela tem o mesmo desenho em 1080p e em 4K; os diálogos de confirmação e o teclado, que não fazem parte da Central, ainda usam tamanhos fixos. A tela do jogo tem à esquerda as ações e à direita pasta, executável, conteúdo, ficha, fonte e fundo, tudo como texto: nome (teclado, vazio recusado, restaurar o original), verificar instalação (não abre jogo), ocultar ou mostrar, escolher ou restaurar o fundo, corrigir executável e corrigir conteúdo (só cadastro local). A correção fica pendente até **Salvar**, mostra atual e novo numa confirmação, preserva nome e ficha e pergunta antes de descartar. O navegador abre na pasta mais próxima que ainda existe.
- **Fundos (B8, B9, A5; `central-gallery.js`):** grade de miniaturas por direções, prévia em tela cheia, "carregar mais" perto do fim; tamanho, fonte, autor e licença aparecem como texto e nenhum link externo é aberto.
- **Adicionar jogo (A1 a A11):** formulário em linhas: executável (confirma arquivo e pasta; nada é aberto), nome (sugerido pelo arquivo ou pela pasta, trocado pela ficha só se a pessoa não o editou), ficha do catálogo (cartões com painel lateral, "Sem ficha" e "Buscar com outro nome"), capa, fundo (galeria ou imagem do PC, um só vale), mais detalhes (descrição, ano 1900 a 2199, plataformas, estúdios, editoras e gêneros, até 20 itens e 1000 caracteres, "Quadrado" limpa o campo), importar ficha `.json` e **Adicionar à biblioteca** (avisa se o executável já está cadastrado).
- **Revisão (`/api/hub/settings`):** o servidor exige `revision` e responde 409 com o código `stale-revision` se a tela estiver desatualizada; ocultar e mostrar internamente não checam, mas incrementam. `hub.js` e `advanced.js` recarregam o estado ao receber o código. O `pc-settings` ganhou a mesma regra na fase 4 (abaixo).
- **Testes:** `tests/central.mjs` (fluxos, prazos, tempo esgotado, repetição), `tests/ui-package.mjs` (arquivos fora da TV), `Host.Tests/CentralLibraryTests.cs` (`--verify-central`: revisão, caminhos ao importar e corrigir) e `tests/hub-integration.mjs`.

### Configurações (fase 4: `tv/central-settings.js`, `central-control.js`, `central-system.js`, `PcSettingsTrial.cs`)

Terceira aba da Central do app, **Configurações**, aberta por **Configurações do PC** (`#openPcSettings`, na seção Controle do menu, só no PC). As seções aparecem nesta ordem (decidida em `central-settings.js`, não pela ordem de carga): **Tela e som, Controle, Pastas e busca, TV e Streemu, Sistema**. Os três arquivos são só do PC: carregados sob demanda por `loadPcUi`, fora das listas fixas da TV (`Empacotar-TV.ps1`, `Verificar-Pacote.py`, `TvInstaller.cs`) e sem referência em `index.html`. Cada seção abre uma tela própria na pilha, com foco exclusivo; confirmar, voltar e o atalho não repetem.

- **Pastas e busca (P1 a P6):** adicionar e remover pasta (navegador de arquivos), buscar na Steam, **Busca automática** (uma linha só: Desligada, 1, 5, 15 ou 30 min; ◀ ▶ ajustam e confirmar abre a escolha; grava `automatic` e `intervalMinutes` juntos, com o mesmo efeito de antes nas preferências), "Buscar jogos agora" e o resultado das buscas (avisos por pasta).
- **Tela e som (C1, C2, C4):** monitor usado como TV, saída de áudio ao iniciar o jogo e restaurar a TV ao terminar.
- **Controle (C3, C5 a C8):** tipo de controle e trocar confirmar e voltar passam por **teste com volta automática** (abaixo); atalhos do launcher e do mouse (captura por `/api/hub/controller-capture`), mouse pelo controle (sensibilidade, gesto) e cliques, e microfone e Bluetooth como liga e desliga.
- **TV e Streemu (C9, C10, L8):** acesso da TV pela rede, código para conectar uma TV, configurar a TV Samsung e conectar, cancelar e desconectar o Streemu. Quem ainda não fez a parte de Samsung/Streemu vê um aviso com "Fazer depois"; o fluxo em si continua no primeiro uso (`SPFirstRun.openTv`). Não reimplementa o download do Tizen, a elevação (UAC) nem o login Samsung.
- **Sistema (C11, C13 a C16, L7):** atualizações (verificar, aplicar com confirmação, atualização automática, aviso lido), estado do sistema, **diagnóstico** (resumo por `GET /api/hub/diagnostics`; abrir os arquivos continua em `POST /api/hub/diagnostics/open`), refazer a configuração inicial, pausar e reativar o Streemu Play (avisa que o ícone da bandeja é o caminho de volta) e sair (com confirmação). C12 (opções do jogo) continua em Opções.
- **Conexão do PC (L9):** em janela do PC, o painel de conexão nas Opções não mostra endereço nem código; o próprio PC é o servidor. A TV mantém o painel como estava.
- **Gerenciar este jogo:** botão em Opções do jogo (`#manageGame`, só no PC) que abre a tela do jogo da Central (`SPCentral.openGame`).
- **Revisão no `pc-settings`:** `PcPreferences.Revision` sobe a cada gravação que muda um campo editável. `POST /api/hub/pc-settings` com `revision` antigo recebe 409 `stale-revision`; sem `revision` é aceito (pacotes antigos da TV e do app), e `revision` não numérica também é 409. `hub.js` e `advanced.js` recarregam o estado ao receber o código.
- **Teste com volta automática (`/api/pc-settings/trial`, `/confirm`, `/revert`):** o servidor aplica o ajuste (tipo de controle ou troca de confirmar/voltar), guarda o valor anterior em `pc-settings-trial.json` e volta sozinho em 15 s se ninguém confirmar. A volta restaura **sempre** os campos do teste (tipo de controle, confirmar/voltar e opções do controle) a partir do anterior e preserva qualquer outro campo que outra tela tenha mudado nesse meio tempo. Durante o teste, `/api/hub/pc-settings` (Central web, app antigo da TV) recusa com 409 (`trial-pending`) o pedido que mudaria esses campos; os demais campos passam. Se a gravação da volta falhar, `/revert` responde erro (não diz que voltou) e o servidor tenta de novo sozinho; falha inesperada é registrada no diagnóstico e o pendente é descartado, sem derrubar o app. O pedido para iniciar exige `revision`. Um teste por vez. O estado fica no disco: se o app fechar no meio, a volta acontece na próxima partida (`Recover()`). A contagem na tela é só informativa; qualquer saída diferente de "manter" chama a reversão (idempotente). As três rotas ficam fora de `/api/hub` e só aceitam a janela do PC (`sp-desktop`, loopback, host `127.0.0.1`, origem exata no POST), como `/api/files`.
- **Prazos (`central.js limitFor`):** leitura e gravação de ajustes 15 s; atualização, reinício, sair, abrir diagnóstico e pareamento local 30 s. Estourou o prazo: a tela lê o estado antes de qualquer coisa e não repete sozinha.
- **Fase 5:** atalho, protocolo e bandeja abrem a Central interna (L6); ver "Avisos da Central".
- **Testes:** `tests/central-settings.mjs` (todas as seções, revisão antiga, teste com volta, avisos), `tests/ui-package.mjs` (arquivos fora da TV), `tests/hub-integration.mjs` (revisão, 409 e diagnóstico), `tests/files-integration.mjs` (rotas do teste exigem a sessão da janela) e `Host.Tests/PcSettingsTrialTests.cs` (`--verify-trial`: confirmação, volta por prazo, volta depois de reiniciar, revisão trocada, um teste por vez). Os testes de preferências do host foram ajustados ao novo contador de revisão.

### Ordem dos menus e botão Tela (2026-11-30)

**Configurações do launcher** (`#options`), nesta ordem: Saída de áudio, Monitores do PC, Entrada do PC (HDMI, quando houver), **Jogos** (Biblioteca de jogos, Adicionar jogo, Buscar jogos instalados), Transmissão (quando houver), **Controle** (no PC vira Configurações do PC: Configurações do PC, Configurações avançadas e a dica "Mouse no touchpad", que é só texto e não recebe foco), Aparência (Jogo ao fundo) e Conexão com o PC. **Atualizar estado** saiu: o launcher já se atualiza a cada 4 s. **Configurações avançadas** (`#advanced`): Controle, telas e som; Pastas de jogos; TV Samsung; Windows e Steam; Mais opções (relatórios de problemas e a Central do PC no navegador, que só aceita mouse e teclado).

**Botão Tela** (`#screenButton`, no topo, ao lado do volume, com o mesmo desenho do chip `.volume-chip`): só aparece com um jogo em execução, e só no PC. O símbolo é o do **Quadrado** (`1002`), assim como o Triângulo é do volume: com o launcher à frente e nenhum painel aberto, o Quadrado abre o seletor (`handleScreenKey` em `app.js`); o mouse clica no botão. O seletor (`SPCentral.chooseDisplay`, `tv/central.js`) lê `GET /api/displays/game` (`{displays:[{id,label,primary,tv,current}],running}`, prazo 15 s), marca a tela atual com ✓ e a etiqueta **Jogo aqui** (mais **Principal** e **TV**), e ao confirmar chama `POST /api/games/{running}/move-to-display` com `{display}` (prazo 30 s), mostrando **Movendo…** e depois o sucesso ou o texto de erro que o host devolveu (400/409, em português). Fica aberto depois de mover; voltar fecha e devolve o foco ao botão. Escolher a tela atual não chama o PC; sem jogo aberto a lista fica vazia e explica o motivo. Direções, confirmar e voltar bastam, com foco exclusivo na pilha `SPUi`.

Testes: `tests/screen-picker.mjs` (botão e seletor, com o PC simulado), `tests/ui-package.mjs` (ordem dos menus e do botão no HTML), `tests/central.mjs` e `tests/central-settings.mjs` (biblioteca e ordem das seções). Eles não substituem o teste com controle físico nem a renderização no WebView real.

### Testes

`tests/file-browser.mjs` (tela, teclas e erros com PC simulado), `tests/files-integration.mjs` (app real em `--preview-library`, porta 47979: anônimo, chave local, chave da TV e sessão da Central são recusados) e `Host.Tests/FileBrowserTests.cs` (`--verify-files`: caminhos, listagem, disco de rede, junções, prazo, vagas, recentes, prévia e as rotas com a sessão da janela simulada). `tests/ui-stack.mjs`, `ui-controls.mjs`, `keyboard.mjs`, `ui-package.mjs` (novos, com `tests/helpers/fake-dom.mjs`); `navigation.mjs`, `panel-navigation.mjs`, `controller-focus.mjs`, `volume-ui.mjs` (ampliados); `Core.Tests/NavigationActionTests.cs` e a fila cheia em `Host.Tests`. Eles não substituem o teste com controle físico, a renderização no WebView real nem o teste na TV.
