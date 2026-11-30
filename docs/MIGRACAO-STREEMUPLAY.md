# Migração LazyGaming para Streemu Play

O produto se chamava LazyGaming (até a 0.28.x) e agora é **Streemu Play**. Este documento diz o que mudou de nome, como cada coisa guardada pelas versões antigas é levada para o nome novo sem perda, o que ficou de fora de propósito e quais são os limites. Para a pessoa que usa, o resumo está em `docs/PC-PARA-AMIGOS.md` (seção "Vindo do LazyGaming").

## Convenções

- **Nome visível:** "Streemu Play" (com espaço). Vale para janelas, atalhos, menu Iniciar, Aplicativos do Windows, instalador e textos de interface. Vem de uma constante por camada (`Brand.cs`, `tv/brand.js`, `$Brand` nos scripts), conferida por `tests/brand.mjs`.
- **Nome técnico:** `StreemuPlay` (sem espaço). Vale para solução, namespaces, executável (`StreemuPlay.Host.exe`), pasta do programa (`%LOCALAPPDATA%\Programs\StreemuPlay`), pasta de dados (`%LOCALAPPDATA%\StreemuPlay`), valor de Run, chave de Aplicativos, protocolo (`streemuplay-pc`), tarefa agendada, nomes de arquivo e chaves de armazenamento do navegador.
- **Nome antigo:** só aparece como nome *reconhecido* para migrar ou limpar, concentrado em `src/StreemuPlay.Host/LegacyNames.cs` (C#), em `$Old` nos scripts do instalador/desinstalador e em `tv/storage-migration.js` (TV). `tests/nome-antigo.mjs` falha se o nome antigo aparecer em qualquer outro lugar do repositório, exceto os itens de uma lista explícita (arquivo, texto exato, quantidade e motivo).
- **Regra de segurança da migração:** só se mexe no que é comprovadamente do produto anterior. Item de terceiro com o mesmo nome (atalho que aponta para outro programa, valor de Run de outro caminho, pasta de menu com outro conteúdo) é preservado. Nada é apagado antes de a cópia nova estar conferida.

## Tabela de nomes

| O que | Antes (0.28.x) | Agora | Como migra |
| --- | --- | --- | --- |
| Pasta de dados | `%LOCALAPPDATA%\LazyGaming` | `%LOCALAPPDATA%\StreemuPlay` | Renomeada de uma vez (`Directory.Move`) antes do primeiro uso, pelo host (`DataMigration`, chamado por `AppPaths`). Caminhos absolutos dentro dos JSON são reescritos para a pasta nova. Marcador `migration.json` e diário `migration.jsonl`; refeita com segurança se interrompida em qualquer passo. Recusada, sem alterar nada, enquanto o host antigo estiver aberto (`host.lock`). Se já existir pasta nova, mescla sem sobrescrever o que existe; em conflito vence o estado novo e o antigo é guardado em `StreemuPlay.pre-migracao-*`. |
| Pasta do programa | `%LOCALAPPDATA%\Programs\LazyGaming` (e `.anterior`) | `%LOCALAPPDATA%\Programs\StreemuPlay` | O instalador instala a nova, valida, migra as integrações e só então remove as duas pastas antigas, pelo caminho exato e sem atravessar links. Em falha, a instalação nova é desfeita; rodar o instalador de novo converge. |
| Executável / processo | `LazyGaming.Host.exe` | `StreemuPlay.Host.exe` | Instalador, atualizador, desinstalador, Recuperar-Conexao e Iniciar-Auxiliar-Oculto tratam os dois nomes como "aberto": duas versões nunca rodam juntas. |
| Iniciar com o Windows | Run `LazyGaming` | Run `StreemuPlay` | Migrado só se o caminho COMPLETO do executável no valor (com ou sem aspas, com argumentos, com espaços; `REG_EXPAND_SZ` é expandido) é exatamente o `LazyGaming.Host.exe` da instalação antiga; cópia portátil com o mesmo nome em outra pasta fica como está. No host (`LegacyIntegration.IsLegacyRun`) vale o mesmo caminho exato, ou o executável antigo na mesma pasta do host em execução quando ele já não existe; a escolha (ligado ou desligado) é preservada. Se o valor novo já existe, ele manda e o antigo some. Pelo instalador e, como rede de segurança, pelo host (`LegacyIntegration`). |
| Atalho da área de trabalho | `LazyGaming.lnk` | `Streemu Play.lnk` | Convertido só se aponta para o executável antigo. Instalação nova cria o atalho; atualização respeita se a pessoa o apagou. |
| Menu Iniciar | pasta `LazyGaming` (`LazyGaming`, `Central do LazyGaming`) | pasta `Streemu Play` (`Streemu Play`, `Central do Streemu Play`) | Links que apontam para o executável antigo são convertidos; a pasta antiga sai se ficar vazia. |
| Protocolo do Windows | `lazygaming-pc` | `streemuplay-pc` | O novo é registrado pelo host. O antigo continua como **alias**, reapontado para o executável novo, porque o app da TV 0.28.x (e a Central aberta por versões antigas) ainda abre `lazygaming-pc://open-hub`. Só é tocado se existe com o dono antigo; ao desinstalar, sai junto. |
| Aplicativos instalados | chave `LazyGaming` | chave `StreemuPlay` ("Streemu Play") | A entrada nova é criada antes de a antiga sair; nunca duas entradas, nunca nenhuma. Só remove a antiga se `InstallLocation` é a pasta antiga. |
| Tarefa agendada | `LazyGaming - Auxiliar` | `StreemuPlay - Auxiliar` | Nenhum script do repositório cria essa tarefa. O instalador a converte (XML) e o desinstalador a remove **somente** se a ação aponta para a pasta exata da instalação antiga; tarefa de checkout de desenvolvimento não é tocada. |
| Cliente Sunshine integrado | `LazyGaming integrado` | `StreemuPlay integrado` | Os dois nomes são reconhecidos como o cliente do próprio app. |
| Certificado Samsung | `%USERPROFILE%\SamsungCertificate\LazyGamingTV` e perfil `LazyGaming` | `StreemuPlayTV` / `StreemuPlay` | A pasta/perfil antigos continuam sendo usados no lugar enquanto a nova não existe (e o `author.p12` está lá); nada é copiado nem regenerado. |
| Backups e temporários | `.lazygaming.bak`, `.lazygaming.tmp`, `reframework-before-lazygaming.txt`, `LazyGaming-run-*.zip` | sufixos `streemuplay` | Reconhecidos para restaurar, limpar e podar; o `Configurar-Pokopia.py` remove sobra `.lazygaming.tmp`. |
| Variáveis de ambiente | `LAZYGAMING_*` | `STREEMUPLAY_*` | A nova tem preferência; a antiga vale como reserva (quem definiu no PC não precisa mudar nada). Vale também em `Empacotar-TV.ps1`. |
| Cabeçalhos da API | `X-LG-Time`, `X-LG-Nonce`, `X-LG-Signature`, `X-LG-Client` | `X-SP-*` | O PC aceita os dois, nunca misturados (um conjunto inteiro de um prefixo). Ver `docs/INTEGRACAO-TV.md`. |
| Armazenamento do navegador (TV e Central) | `lazygaming`, `lazygaming-recovery`, `lazygaming-hdmi`, `lazygaming-diagnostic-queue`, `lg-stream-identity`, `lg-stream-settings`; sessão `lg-reopen` | `streemuplay`, `streemuplay-recovery`, `streemuplay-hdmi`, `streemuplay-diagnostic-queue`, `sp-stream-identity`, `sp-stream-settings`; sessão `sp-reopen` | `tv/storage-migration.js`, uma vez por chave: copia se a nova não existe, apaga a antiga só depois de conferir igualdade, mantém as duas se divergirem. |
| Id e package do app da TV | `LazyGame01.LazyGaming` / `LazyGame01` | `StreemuPly.StreemuPlay` / `StreemuPly` | Não há migração: para a Samsung é outro app. Em `tv/config.xml` e `TvInstaller.AppId`. Ver "App da TV". |
| Origem do app da TV (`widget id`) | `https://lazygaming.local/app` | `https://streemuplay.local/app` | O app novo não herda o armazenamento do antigo. |
| Cookies da janela do PC | `lg-desktop`, `lg-hub` | `sp-desktop`, `sp-hub` | Não migram: o valor é sorteado a cada execução do host e morre com ele; não há nada a preservar. |

## Troca da pasta do programa (instalador e atualização)

- **Só renomeações.** A troca usa `Directory.Move` (renomeação na mesma unidade, que falha inteira se algum arquivo estiver aberto), nunca `Move-Item` (que copia pela metade e aninha). Logo depois de o app fechar, algo ainda pode segurar a pasta (processos do navegador interno, antivírus): cada renomeação da etapa `replacing-program` tenta de novo por até 30 s (`-MoveRetrySeconds`), com espera crescente, e cada tentativa vai para o `installer.jsonl` (`result: retrying`, sem caminho); o desfazer (`Restore-Previous`, `Undo-Placement`) tenta do mesmo jeito; na falha final o registro traz o tipo e o HResult da causa real, `attempts` e `moduleUsers` (quantos processos têm módulo carregado da pasta; 0 não prova que nada segura a pasta, pois arquivo aberto e pasta de trabalho de processo não aparecem). A anterior velha sai do caminho por renomeação (`StreemuPlay.descartada-<guid>`) e só é apagada depois de a nova ser validada; em nenhum momento falta a versão que estava instalada.
- **Volta (rollback).** Uma única função restaura a anterior nos três pontos (recuperação de queda, falha na validação, falha final): afasta a pasta atual para `StreemuPlay.falhou-<guid>`, confirma que ela saiu, move a anterior para o lugar e só então limpa a irmã (sem atravessar links; falha na limpeza não muda o resultado). Se não consegue afastar (arquivo preso), não move nem apaga nada e o resultado `failed` diz onde a anterior está. A versão registrada só volta quando a restauração deu certo, e a versão antiga só é reaberta se o executável voltou ao lugar.
- **Instalação manual (sem `-Update`).** Falhou depois da troca e antes de mexer nas integrações do Windows: restaura a anterior. Depois das integrações (Run, atalhos, protocolo) a pasta nova fica, porque as integrações já apontam para ela; a mensagem diz isso.
- **Pasta de preparo.** O pacote é extraído em `StreemuPlay.preparo-<guid>` dentro de `Programs` (mesma unidade da troca, nunca no `TEMP`) e sai no sucesso e na falha. Sobras `falhou`/`preparo`/`descartada` (nome exato com guid, pasta real, filha direta de `Programs`) são varridas no início, e o desinstalador as remove também.
- **Uma por vez.** Atualização, instalação manual e desinstalador usam o mutex `Local\StreemuPlay-Update` (no sandbox, com o nome da pasta de teste). Outra em curso: recusa sem alterar nada.
- **Reabertura.** O instalador só reabre a versão anterior se o processo do `-WaitPid` existiu e saiu de fato (ou já não existia) e nenhum outro host do mesmo executável está aberto. `--lan` do host vira `-Lan` no instalador e a reabertura repassa `--startup --lan`.

## Exceções (não mudam) e motivo

| O que | Valor | Motivo |
| --- | --- | --- |
| Protocolo `streemu://` e pipe `streemu-controle-*` | iguais | São do app Streemu, não do launcher. |
| Arquivo `streemu-ponte.dat` | igual; migra com a pasta de dados | Chave do pareamento com o Streemu, protegida por DPAPI. |
| Entropia DPAPI `LazyGaming.StreemuPonte.v1` (em `StreemuKeys.cs`) | **não pode mudar** | Faz parte da chave de proteção: trocar a entropia tornaria ilegível o arquivo já gravado. É um valor criptográfico, não um nome. |

## Pareamento com o app Streemu: refeito uma vez

O Streemu identifica o launcher pelo **caminho do executável** (`MesmoExe`). O executável mudou de `LazyGaming.Host.exe` em `Programs\LazyGaming` para `StreemuPlay.Host.exe` em `Programs\StreemuPlay`, então o pareamento existente deixa de valer e a pessoa conecta de novo (Central, Streemu, conectar). A chave (`streemu-ponte.dat`) é migrada com os dados e o formato não mudou; o novo pareamento a substitui. Por causa do outro executável e da outra pasta, o Firewall do Windows pode perguntar de novo se permite o aplicativo na rede privada. Ambos os avisos estão em `docs/PC-PARA-AMIGOS.md`.

## App da TV: instalar, parear e remover o antigo

O app novo tem outro id. A Central o instala ao lado do antigo, e os dois ficam na TV até o antigo ser removido manualmente. O app novo começa sem dados: é preciso parear de novo e refazer os ajustes guardados na TV, como a entrada HDMI. Parear o app novo substitui o vínculo anterior. O certificado Samsung que já existe pode ser usado com o id novo. Nada disso foi testado numa TV física.

### Antes da troca, o app antigo continua funcionando

A TV instalada com 0.28.x segue falando com o PC novo: envia `X-LG-*` (aceito), abre `lazygaming-pc://` (alias reapontado), usa suas chaves próprias de `localStorage` (a migração não alcança o app antigo) e mantém o pareamento com o PC, porque a chave de pareamento fica em `pairing.json`, que é migrado com a pasta de dados. Esse pareamento vale até o app novo ser pareado. As chaves do app antigo não passam para o novo, porque a origem é outra.

## Limites conhecidos

- A atualização automática e o pipeline de release foram feitos depois desta migração (veja `docs/PC-PARA-AMIGOS.md` e `docs/DESENVOLVIMENTO.md`). As versões 0.28.x não têm o atualizador: a primeira instalação do Streemu Play com ele é manual.
- O instalador migra a tarefa agendada; o host (rede de segurança para cópias portáteis) não.
- Há uma janela mínima entre o host antigo soltar o `host.lock` e a pasta de dados ser movida; se algo abrir nesse intervalo, o movimento falha com segurança e a migração é refeita na abertura seguinte.
- Pasta antiga de programa que seja link (junction, link simbólico) não é atravessada nem apagada; o instalador avisa para remover manualmente.
- O prefixo `X-LG-`, o alias `lazygaming-pc`, os nomes reservados de variáveis e as chaves antigas do navegador saem quando não houver mais app de TV ou instalação 0.28.x em uso.
- Testado só com raízes isoladas (pastas temporárias e uma subchave de teste em HKCU); nada foi executado contra o perfil, o registro ou os atalhos reais, nem em TV física.

## Como testar

- `tests/Host.Tests` com `--verify-migration` (dados, integrações em chave isolada, cabeçalhos, variáveis, certificado e nomes).
- `tests/installer-migration.ps1` (instalador em raiz isolada, queda em cada etapa), `tests/uninstaller.ps1`, `tests/pc-update.ps1`.
- `tests/storage-migration.mjs` (armazenamento do navegador), `tests/integration.mjs` (cabeçalhos pela API real) e `tests/nome-antigo.mjs` (nenhum uso novo do nome antigo).
