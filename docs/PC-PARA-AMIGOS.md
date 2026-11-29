# Streemu Play no Windows

Launcher local para jogar pelo controle, com um monitor ou várias telas. A “TV” é a tela de jogo escolhida por você: pode ser uma TV HDMI, monitor DisplayPort ou a própria tela do notebook. Não precisa de app Samsung para jogar por cabo. Não inclui jogos, emuladores, ROMs, saves ou cadastros de outra pessoa.

## 0.28.4 — teste com amigos e diagnóstico automático

Versão para testar em outros PCs. Build, testes isolados e instalação local foram verificados; compatibilidade com cada jogo, controle, GPU e TV ainda depende de teste físico.

Os relatórios são coletados automaticamente em `%LOCALAPPDATA%\StreemuPlay\diagnostics`. Cada execução tem contexto do Windows/.NET, GPU/driver, modos de tela, operações e falhas observadas. Exceções, erros da interface PC/TV, operações incompletas, falhas de áudio/telas/foco e códigos de saída dos jogos identificados ajudam a investigar estabilidade. Registros recentes de crash do app e dos jogos conhecidos também são consultados no Windows quando disponíveis. Encerramento sem registro final é identificado na próxima abertura como interrupção; isso sozinho não determina se foi crash, encerramento forçado ou queda de energia.

Falhas geram automaticamente um ZIP na subpasta `reports`, atualizado com intervalo mínimo para evitar carga excessiva. **Configurações avançadas → Relatórios de problemas** prepara o relatório atual e abre a pasta. A coleta funciona sem Internet; erros da interface aguardam conexão com o próprio auxiliar. Compartilhe o ZIP para análise junto com uma descrição curta do que estava fazendo. Nada é enviado automaticamente a GitHub, desenvolvedores ou servidores externos.

Os pacotes contêm somente os arquivos de diagnóstico previstos. Configurações completas, pareamentos, chaves, senhas, corpos HTTP, comandos de jogo, saves e dumps de memória não são copiados; mensagens são filtradas para remover caminhos pessoais, credenciais, URLs e emails. O histórico mantém até dez execuções/relatórios; cada log tem rotação de aproximadamente 1 MiB. Falha de disco/permissão na coleta não interrompe o jogo. O instalador também registra etapa e código de erro nessa pasta. Um crash nativo, desligamento abrupto ou falha anterior ao início do app pode deixar apenas a indicação de interrupção e os eventos disponíveis no Windows.

Teste primeiro instalar/abrir, navegar pelo controle, fechar/reabrir o painel, trocar áudio, iniciar/encerrar um jogo e conferir a restauração das telas. Depois amplie para seus outros jogos. A preparação tenta usar a tela/resolução escolhida e confere a área útil da janela; a escala interna de renderização continua sob controle de cada jogo. Balatro tem perfil temporário com resolução explícita e restauração seletiva de vídeo. Avisos transitórios somem em cerca de 2,8 s.

## Instalar com o StreemuPlay-Setup.exe

1. Baixe `StreemuPlay-Setup-<versão>.exe` (e, se quiser conferir, o `.sha256` ao lado).
2. Execute. O Windows pode mostrar “O Windows protegeu o computador”, porque o instalador não tem assinatura digital: clique em **Mais informações → Executar assim mesmo** somente se recebeu o arquivo de quem confia.
3. A instalação é só para o seu usuário, sem administrador: programa em `%LOCALAPPDATA%\Programs\StreemuPlay`, atalhos **Streemu Play** (área de trabalho e menu Iniciar) e **Central do Streemu Play**. Cada arquivo é conferido por SHA-256 antes de instalar.
4. Ao terminar, o Streemu Play abre em tela cheia para a configuração inicial de tela, controle, som, jogos, Windows e integração Samsung opcional, pelo controle ou pelo mouse. O desenho do seu controle mostra qual botão abre o launcher e como ligar o mouse; **Mudar botão** troca o atalho. Sem WebView2, a configuração abre na Central do navegador.

Atualizar: saia do Streemu Play pelo ícone da área de notificação e execute o instalador novo; configurações, biblioteca e artes (`%LOCALAPPDATA%\StreemuPlay`) são preservadas e a versão anterior fica em `StreemuPlay.anterior`. Desinstalar: **Configurações → Aplicativos → Streemu Play**. Por padrão os dados ficam; marque **Apagar também configurações, biblioteca e cache** para remover toda a pasta `%LOCALAPPDATA%\StreemuPlay` (configurações, catálogo, capas, WebView2, logs e pareamentos; será preciso configurar e parear de novo). Jogos e saves nunca são apagados. O desinstalador recusa enquanto o Streemu Play estiver aberto ou houver sessão/restauração de telas pendente. Requer Windows 10/11 64 bits e Microsoft Edge WebView2 Runtime (já presente na maioria dos Windows 11).

Nesta versão o launcher do PC não mostra o modo Stream: jogar é pela tela escolhida (cabo). Use os relatórios padronizados descritos acima se algo parar de responder; o histórico anterior do controle continua em `controller-diagnostics.jsonl`.

### Vindo do LazyGaming (0.28.x)

O produto antes se chamava LazyGaming. Ao instalar o **Streemu Play** por cima, o instalador faz tudo sozinho e sem perder nada: biblioteca, configurações, artes e diagnósticos são levados para `%LOCALAPPDATA%\StreemuPlay`; "iniciar com o Windows" continua ligado ou desligado como você deixou; os atalhos antigos viram **Streemu Play** e **Central do Streemu Play**; a pasta `%LOCALAPPDATA%\Programs\LazyGaming` sai e não sobra uma segunda entrada em Aplicativos. Saia do aplicativo antes de instalar; o instalador recusa se o programa estiver aberto ou houver sessão de jogo pendente.

Duas coisas mudam uma vez só:

- **O pareamento com o app Streemu é perdido e precisa ser refeito** (Central, Streemu, conectar). O Streemu confere o launcher pelo caminho do executável, que mudou para `StreemuPlay.Host.exe`.
- **O Firewall do Windows pode perguntar de novo** se pode permitir o aplicativo na rede privada, porque o executável tem outro nome e outra pasta. Responda que sim, como da primeira vez.

O app da TV já instalado continua funcionando com o PC novo (o pareamento com a TV é mantido). Ele só troca de nome quando você instalar uma versão nova do app na TV; o id interno dele não muda nesta etapa. Detalhes técnicos, tabela de nomes e limites em [MIGRACAO-STREEMUPLAY.md](MIGRACAO-STREEMUPLAY.md).

## Configuração inicial automática — PC 0.21

Na primeira abertura, a Central pede apenas tela de jogo, controle quando não for reconhecido, atalho para abrir/ocultar o launcher, áudio e uso das outras telas. Use **Gravar no controle**, solte os botões e faça o gesto desejado (segurar ou duplo toque); duração e gesto também podem ser ajustados depois. Salvar não muda as telas naquele momento. Atualizações preservam escolhas existentes. O padrão é Select+Start por1s; no DualSense com microfone disponível, dois toques no microfone abrem o launcher e segurar por1,5s alterna o mouse por touchpad, com clique físico. **Usar padrão** restaura esses atalhos. **Configuração inicial**, nas configurações, permite rever o assistente.

O modo Automático identifica DualSense pela interface HID e só anuncia capacidades após um relatório válido. Touchpad/clique e atalhos de microfone disponíveis são usados automaticamente, respeitando personalizações. Bluetooth básico continua sem capacidades que o relatório não fornece. Sem controle detectado, escolha o tipo ou deixe a detecção automática para conectar depois.

PC0.21.1 solicita automaticamente os recursos completos quando um DualSense conecta em Bluetooth básico. Se o controle recusar, Create+Options permanece como alternativa para abrir; USB disponibiliza microfone e touchpad. O controle detectado aparece na Central sem recarregar. Em Opções avançadas do controle, é possível desativar futuras solicitações Bluetooth; reconecte o controle para retornar ao modo básico.

Confirmar e voltar seguem os botões inferior/direito no DualSense e Xbox. Nintendo detectado ou escolhido usa A para confirmar e B para voltar automaticamente; a troca manual fica nas opções avançadas. Essas escolhas só afetam o StreemuPlay.

Uma tela Samsung é identificada pelo nome/identidade fornecida pelo Windows. Um cartão discreto sugere a integração **se** for TV Tizen compatível; identificar a marca não comprova modelo/sistema. **Agora não** dispensa o cartão de forma persistente. Ao escolher **Configurar agora**, a integração habilita a rede local, procura a TV e tenta preparar ferramentas/certificado/instalação conforme os requisitos abaixo. As demais opções ficam em Configurações avançadas e na Central.

Ao sair do aplicativo, a Central mostra uma tela offline com **Abrir Streemu Play**. O Windows registra um comando local fixo para reabrir a Central; o navegador pode pedir autorização para abrir o aplicativo. Se o registro não estiver disponível, use o atalho da área de trabalho. O endereço recebido pelo protocolo não é executado como comando. A sessão antiga da Central não é reutilizada após reiniciar.

## Primeiro uso

1. Extraia o ZIP para uma pasta fixa e abra `Central-StreemuPlay.cmd`. O pacote padrão para Windows x64 inclui os runtimes .NET; o WebView2 Runtime precisa estar instalado no Windows.
2. Em **Configurações**, escolha a tela de jogo e a saída de áudio. Uma tela única funciona automaticamente. Com várias telas e um único HDMI, esse HDMI é a sugestão automática; prefira salvar a tela certa para evitar ambiguidade. A escolha usa a identidade física, não o número do monitor. Se ela sumir, o app solicita correção e não escolhe outra silenciosamente.
3. Por padrão os outros monitores continuam ligados durante o jogo. Ative **Apagar outras telas ao jogar** para deixar só a tela escolhida ligada na sessão. Com uma única tela, ambas as escolhas conservam a tela de jogo. Em várias telas, preserva os modos e a disposição relativa dos monitores. Telas clonadas/origens sem espaço podem exigir ajustar o Windows antes; não há garantia para qualquer combinação arbitrária de GPUs, docks ou cabos.
4. Por padrão, ao terminar a sessão, os monitores anteriores voltam e a tela de jogo permanece disponível. Ative **Restaurar também o estado anterior da TV** para recuperar exatamente o estado anterior, inclusive uma TV inicialmente desativada. Uma instalação anterior conserva sua política de restauração até você alterá-la. Isso controla o display no Windows, não a energia física da TV.
5. Em **Pastas e busca**, adicione suas pastas. Steam instalada é descoberta separadamente. Cadastre executáveis diretos/recomps em **Adicionar jogo**. Para Eglantine, selecione o executável e conteúdo NUP/ExeFS. A busca não abre jogos. Outros emuladores ainda precisam de adaptadores próprios; não há interpretação universal de ROMs ou comandos livres.
6. Abra o atalho **Streemu Play** (ou `Abrir-StreemuPlay.cmd` no ZIP). Escolha o jogo e **Jogar**; no PC o destino é por cabo. Trocar/encerrar usa o jogo identificado e pede confirmação; forçar avisa sobre perda de progresso. O painel sozinho não altera telas. A restauração acontece após cinco segundos sem jogo/abertura pendente.

Jogos e versões/idiomas ficam sob uma ficha; os arquivos precisam existir no PC de cada pessoa. O launcher continua dependendo da configuração correta dos controles dentro de cada jogo/emulador. Não copia saves nem configura gráficos universalmente. A tela de jogo usa o modo nativo preferido do Windows, sem impor Samsung ou 4K/60.

## Controles preparados

| Controle | Caminho | Situação |
| --- | --- | --- |
| DualSense | HID compartilhado USB/Bluetooth | Base existente; novos atalhos e analógico ainda exigem teste físico. Bluetooth básico pode omitir microfone/touchpad. |
| Xbox One / Series e compatíveis | XInput do Windows | Adaptador/polling implementados e testes sintéticos; sem validação física nesta revisão. |
| 8BitDo Ultimate | Modo XInput compatível com o modelo | Mesmo adaptador Xbox. No Ultimate Bluetooth original, o fabricante documenta XInput em USB/2,4 GHz; Bluetooth é outro modo. Conferir o modelo exato. |
| Nintendo Switch Pro original | HID completo 0x30, experimental | Leitura preparada, centro nominal dos analógicos; sem inicialização USB/calibração nativa ou teste físico. Não promete funcionar em toda conexão. |
| Joy-Con / outros HID | Ainda não implementado | Se já aparecer como XInput por uma configuração existente no PC, pode usar esse caminho; o pacote não instala drivers ou mapeadores. |

Fontes: [formato Nintendo documentado no driver Linux](https://github.com/torvalds/linux/blob/master/drivers/hid/hid-nintendo.c), [Microsoft XInput](https://learn.microsoft.com/en-us/windows/win32/xinput/getting-started-with-xinput), [8BitDo Ultimate Bluetooth](https://support.8bitdo.com/faq/ultimate-bluetooth-controller.html), [8BitDo Ultimate 2,4 GHz](https://support.8bitdo.com/faq/ultimate-2-4g-controller.html).

D-pad/analógico esquerdo navega; botão inferior confirma e o da direita volta. Pode inverter confirmar/voltar. Padrão de abertura: **Select + Start por 1 s** (View/Menu, Create/Options ou −/+). Padrão de mouse: **clique dos dois analógicos por 1 s**. Os atalhos aceitam combinações e duplo toque ou hold de 0,5–3 s. Devem começar soltos após conectar/alterar configuração. O microfone DualSense conserva seus atalhos, com opção de desativá-los.

Em modo mouse, o analógico direito move o ponteiro com zona morta, curva de precisão e velocidade ajustáveis. Botão superior direito faz clique esquerdo; superior esquerdo faz clique direito, ambos configuráveis. Inclinação pequena move devagar; inclinação maior acelera. Não há clique repetido ao segurar. Touchpad DualSense continua disponível. Ative o mouse com jogo/sessão ou painel em foco; ao terminar/ocultar sem sessão, desconectar ou mudar configuração, o mouse é desativado.

Botões traseiros/macros do 8BitDo não são botões independentes do XInput: configure no software do fabricante para emitir a combinação escolhida. O launcher não grava macros no controle. Não usa botão Xbox/Home, que pode pertencer ao sistema. Em automático, prioriza DualSense, depois primeiro slot XInput e Switch Pro; configure o tipo se houver mais de um. Não há navegação simultânea por vários controles ou seletor por slot nesta revisão.

O painel exige foco e soltura inicial; não instala controle virtual nem captura o gamepad exclusivamente. Jogos que leem input sem foco podem reagir também. Atalhos devem ser escolhidos sem conflito com o jogo.

## Ícone e pausa

O auxiliar aparece na área de notificação do Windows com um L verde (ativo) ou cinza (pausado). O Windows pode colocá-lo nos ícones ocultos; você pode fixá-lo pela própria barra. Duplo clique abre a Central. O menu oferece abrir launcher, Central, pausar/ativar e sair. A Central também permite ativar/pausar.

Pausar desliga a leitura do controle, mouse e busca automática e bloqueia novas aberturas/trocas de telas pelo launcher. Não fecha o jogo atual e mantém a recuperação de telas/áudio ao terminar a sessão; fechamento normal de jogo continua disponível. A escolha de pausa é guardada entre reinicializações e atualizações. Sair/fechar para atualizar exige ausência de jogo, abertura pendente e sessão. Não instala autostart por conta própria.

## Atualização automática

A partir da versão que traz esta função, o Streemu Play procura sozinho uma versão nova de vez em quando e a instala quando você não está usando o PC para jogar. **Central → Configurações → Atualizações** mostra a versão instalada, o que está acontecendo e tem três controles: o interruptor **Atualizar automaticamente** (vem ligado), **Procurar agora** e **Atualizar agora**.

- **O que ela olha:** apenas a última release estável e publicada de `Streemu/StreemuPlay` no GitHub, num endereço fixo no programa. Rascunhos e pré-lançamentos são ignorados. Nada seu é enviado além do nome do programa e da versão (cabeçalho `User-Agent`): sem cookie, sem identificador, sem dados da biblioteca. Sem internet, ou sem release, nada acontece e nada é mostrado. As consultas são espaçadas (horas, com variação) e, se falharem, espaçam ainda mais.
- **Desligado quer dizer desligado:** com o interruptor desligado o programa não faz nenhuma consulta nem download sozinho. **Procurar agora** e **Atualizar agora** continuam funcionando, só a pedido.
- **Só quando está livre:** a instalação espera não haver jogo aberto, sessão ou restauração de telas pendente, live do Streemu no ar, launcher aberto ou em foco, app da TV conectado, pareamento, instalação do app da TV, preparação das ferramentas Tizen ou do certificado Samsung nem gravação de atalho do controle. Isso é conferido de novo no último instante. Se algo estiver impedindo, **Atualizar agora** diz o quê.
- **O que muda e o que não muda:** só a pasta do programa (`%LOCALAPPDATA%\Programs\StreemuPlay`). A atualização nunca grava `pc-settings.json` nem mexe em iniciar com o Windows, no atalho da área de trabalho, na biblioteca, nas capas, no pareamento com a TV, na ponte com o Streemu, no perfil do navegador embutido ou na configuração inicial. As escolhas feitas por versões mais novas que esta ainda não conhece são guardadas e devolvidas intactas.
- **Como a troca acontece:** o programa baixa o pacote para `%LOCALAPPDATA%\StreemuPlay\updates`, confere tamanho e SHA-256, extrai com verificação de caminhos e chama o instalador da versão nova (PowerShell do sistema, sem janela). O Streemu Play fecha normalmente, a pasta é trocada e ele reabre sozinho em segundo plano, como o "iniciar com o Windows". A versão anterior fica em `StreemuPlay.anterior` até a seguinte.
- **Se algo der errado:** qualquer falha na troca volta a versão anterior e a reabre. Se a versão nova abrir mas não confirmar que está saudável, ela é desfeita desde que o processo novo não esteja rodando (nada é encerrado à força; se estiver rodando, só aparece um aviso). O app mostra uma vez "Atualizado para a versão X" ou o motivo da falha. Uma versão que falhou duas vezes não é tentada de novo sozinha; **Atualizar agora** ainda tenta.
- **Cópia portátil:** só a instalação feita pelo `StreemuPlay-Setup` (pasta acima) se atualiza sozinha. Uma cópia extraída do ZIP em outra pasta só recebe o aviso de que há versão nova; atualize-a manualmente como abaixo.
- **Versões 0.28.x:** não têm o atualizador. Quem está nelas precisa instalar uma vez, manualmente, o `StreemuPlay-Setup-<versão>.exe` mais novo; dali em diante a atualização é automática.

Limites honestos: o SHA-256 do `versao.json` vem da **mesma release** que o pacote, então protege contra download corrompido ou truncado, mas não contra uma conta do GitHub comprometida; os executáveis e o instalador **não são assinados digitalmente**. Quem publica a release é uma pessoa, depois de conferir o rascunho (veja `docs/DESENVOLVIMENTO.md`).

## Atualização manual (cópia portátil ou ZIP)

Cada ZIP tem versão e `release.json` com arquitetura e SHA-256 dos arquivos. Programas ficam na pasta extraída; biblioteca, atalhos de controle, tela escolhida e demais preferências ficam em `%LOCALAPPDATA%/StreemuPlay`. Atualizar os binários não substitui esses dados. Os atalhos devem apontar sempre para a mesma pasta fixa.

1. Receba o novo ZIP de uma origem confiável e extraia para **outra pasta**. O hash detecta corrupção; não é assinatura nem comprova a origem.
2. Encerre o jogo pelo launcher, aguarde a restauração e use **Central → Configurações → Fechar auxiliar para atualizar**.
3. Na pasta do **novo** pacote, execute:

```powershell
powershell -NoProfile -File .\Atualizar-PC.ps1 -InstallationDirectory 'D:\Aplicativos\StreemuPlay'
```

O destino é sua instalação anterior. Pode conferir previamente com `-VerifyOnly`. O atualizador recusa downgrade e mesma versão (a mesma versão só passa na troca do produto anterior para o Streemu Play), arquitetura diferente, pacote adulterado, caminhos externos/links, auxiliar em execução e snapshot de sessão pendente. Prepara uma pasta separada, guarda a instalação anterior ao lado e confere a versão do novo executável; falha nessa conferência restaura os binários anteriores. Não encerra jogos/processos, não reinicia o Windows e não apaga dados/saves. Depois, abra o atalho habitual.

Se a instalação anterior for do LazyGaming (0.28.x), o atualizador aceita: a pasta continua com o nome antigo, mas passa a conter o `StreemuPlay.Host.exe` novo (o `LazyGaming.Host.exe` fica na pasta de backup). Na primeira abertura o aplicativo leva dados, "iniciar com o Windows" e atalhos para os nomes novos. O pacote novo precisa ser do Streemu Play; para trocar também a pasta e a entrada em Aplicativos, prefira o instalador (`StreemuPlay-Setup`).

A primeira versão desse fluxo é 0.18.0; instalações anteriores sem `release.json` precisam ser preparadas separadamente. As releases ficam no GitHub; a instalação por `StreemuPlay-Setup` se atualiza sozinha (seção acima) e as demais cópias, manualmente. O instalador não tem assinatura digital. Evoluções devem manter leitura dos dados anteriores e fazer backup antes de migrá-los; uma migração futura não pode presumir compatibilidade de downgrade.

## Integração Samsung Tizen opcional

A Central oferece **Permitir conexão do app Tizen pela rede local**. Salve com a sessão encerrada, use Sair e abra o auxiliar novamente. O padrão do pacote é acesso somente neste PC; com a opção ativa ele atende IPv4 privado 10.x, 172.16–31.x e 192.168.x, na sub-rede das interfaces locais. Um atalho com `--lan` continua forçando o acesso LAN. Não expõe na Internet nem instala regra de Firewall automaticamente.

O ZIP inclui `TV-opcional` com fontes/runtime, licenças e empacotador, sem certificado, segredo ou vínculo de outra TV. Requer Samsung Tizen 6+ e APIs compatíveis; a única família fisicamente validada até aqui é a CU7700 do projeto. Cada TV precisa de modo de desenvolvimento e certificado/perfil local autorizado. Na pasta `TV-opcional`, prepare e assine com Tizen Studio:

```powershell
powershell -NoProfile -File scripts/Empacotar-TV.ps1 -StageOnly
powershell -NoProfile -File scripts/Empacotar-TV.ps1 -TizenCli 'C:\tizen-studio\tools\ide\bin\tizen.bat' -SigningProfile 'SEU_PERFIL'
```

Instalar o WGT é uma etapa separada, direcionada à TV correta. Atualizações TV devem manter identidade do app e certificado de autor; não reutilize os certificados privados de outra pessoa. Não há root, firmware, menu de serviço, boot ou configuração global de teclas envolvidos.

Com PC/TV na mesma rede privada e acesso permitido pelo Firewall, gere o código na Central e informe endereço/código no app TV. Novo pareamento substitui o anterior; na mesma TV use a recuperação existente. Pareamento inicial e reserva continuam separados do acesso local PC. A tela HDMI escolhida na Central é o destino de jogo; entrada HDMI física da TV também precisa corresponder ao cabo. Home preserva o retorno. Sem app instalado ou sem APIs compatíveis, permanece possível jogar pelo launcher Windows na TV por HDMI.

O motor Stream continua disponível para setups com Sunshine/Moonlight já preparados, GPU/rede compatíveis e pareamento próprio. Ativar Tizen não instala Sunshine, drivers ou serviços, nem comprova desempenho/streaming. Instalação, navegação, HDMI/áudio e stream precisam de validação física em cada novo modelo.

## Gerar um pacote

```powershell
powershell -NoProfile -File scripts/Distribuir-PC.ps1
```

Gera ZIP Windows x64 com runtimes, licenças, guia, atualizador, fontes correspondentes do Streemu Play e fontes/build do Moonlight Tizen 1.19.0 em uma pasta nova sob `outputs/distribution`. `-FrameworkDependent` cria pacote menor, exigindo .NET Desktop e ASP.NET Core Runtime 10 no destino. WebView2 é requisito separado. Não instala nem publica online. Acesso local é o padrão; `--lan` precisa ser solicitado explicitamente para o app TV. Sem autostart, serviço, Firewall ou configuração de TV automáticos.

## TV Samsung (opcional, instalação automática)

Se o Windows detectar uma tela Samsung, o último passo do primeiro uso oferece **Jogar pelo controle da TV?** (também em Configurações avançadas → Conectar TV Samsung). Em **Configurar agora** o Streemu Play procura a TV na rede e instala ou atualiza o app sozinho assim que tudo estiver pronto, mostrando o que falta:

1. TV Samsung com Tizen ligada, na mesma rede do PC.
2. Na TV: Apps, digitar 12345, ligar **Developer Mode** e informar o endereço deste PC (o assistente mostra). Se a TV pedir para reiniciar, reinicie-a você mesmo.
3. Tizen Studio e um certificado Samsung para essa TV. O Streemu Play acha o Tizen Studio já instalado ou o instala sozinho a partir do site oficial (você aceita a licença e confirma a permissão do Windows). O certificado é criado pelo próprio app: você entra na sua conta Samsung na página oficial e ele gera os certificados com o DUID da TV, guardados em `%USERPROFILE%\SamsungCertificate\StreemuPlayTV` (guarde essa pasta: sem ela, atualizações do app na TV são recusadas). Se preferir, o Certificate Manager continua disponível.
4. Permitir o Streemu Play na rede privada se o Firewall perguntar.

Depois de instalado pelo próprio auxiliar, o app abre na TV e tenta usar o convite de instalação para encontrar e parear com esse PC automaticamente. O convite tem prazo e uso único; se não funcionar, use o código mostrado no PC. Atualizações mantêm o vínculo existente. Sem esses requisitos tudo continua funcionando por cabo.
