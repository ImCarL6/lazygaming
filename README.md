# Streemu Play

*Antes chamado LazyGaming.*

**0.29.0 — versão de teste para amigos (Windows x64).** Inclui teclado virtual, navegador de pastas e biblioteca e cadastro de jogos pelo controle. Instalação por usuário, configuração inicial pelo controle e relatórios automáticos de falhas/estabilidade. Os relatórios ficam em `%LOCALAPPDATA%\StreemuPlay\diagnostics`, com ZIPs em `reports`; **Configurações avançadas → Relatórios de problemas** abre a pasta. A coleta é local; compartilhar o ZIP é uma ação do usuário. [Instalação, diagnóstico e limites dos testes](docs/PC-PARA-AMIGOS.md).

O Streemu Play é um launcher para escolher, abrir, continuar e encerrar jogos do PC pela TV Samsung ou por uma janela executável no Windows. Biblioteca e interface compartilhadas; DualSense conectado ao PC. HDMI é o caminho principal, com streaming Moonlight integrado como alternativa.

## Estado e repositório

Streemu Play é o nome do produto (antes LazyGaming). O nome visível é "Streemu Play"; o técnico é `StreemuPlay` (solução, executável `StreemuPlay.Host.exe`, pastas, protocolo `streemuplay-pc`). Quem vem da 0.28.x não perde dados nem fica com dois aplicativos: o instalador e o próprio aplicativo migram dados e integrações do Windows. Na TV, o id do app mudou: é preciso instalar o app novo, parear de novo e remover o antigo. Tabela de nomes, exceções e limites em [docs/MIGRACAO-STREEMUPLAY.md](docs/MIGRACAO-STREEMUPLAY.md).

| Referência | Situação em 29/11/2026 |
| --- | --- |
| Fontes | PC 0.29.0; app da TV 0.28.5. Versões publicadas: [releases](https://github.com/Streemu/StreemuPlay/releases). |
| Integração | `main` é a linha principal; mudanças entram por branches curtas e pull requests com CI aprovado. |
| Validação | CI prepara e verifica pacotes; assinatura, instalação e aceite físico são etapas separadas. |

O monorrepositório reúne auxiliar Windows, interface PC/TV e testes. O fluxo de branches, commits, revisão e releases está em [CONTRIBUTING.md](CONTRIBUTING.md). As notas de cada release registram sua validação e limites. A versão das fontes não comprova a versão instalada no PC ou na TV.

## Usar no PC

Requisitos: Windows 10/11, .NET 10 Desktop Runtime e ASP.NET Core Runtime, WebView2 Runtime, rede local confiável e jogos instalados. Para compilar: SDK .NET 10, Node.js 22+, Python 3.12+ e PowerShell.

```powershell
python -m pip install -r requirements-dev.txt
python scripts/Obter-Motor.py
powershell -NoProfile -File scripts/Testar.ps1
powershell -NoProfile -File scripts/Publicar-PC.ps1
```

Instalador para compartilhar (ZIP de distribuição + `StreemuPlay-Setup-<versão>.exe` via IExpress do Windows, por usuário, sem assinatura digital):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Construir-Instalador-PC.ps1
```

O executável fica em `outputs/pc-package/StreemuPlay.Host.exe`. Execute com `--lan` para disponibilizar o auxiliar na rede local. Com o auxiliar aberto, `--open-launcher` abre a interface nativa e reutiliza a instância. Os scripts não instalam serviço, tarefa automática, regra de Firewall nem alteram uma instalação existente. Se necessário, permita o executável somente na sua rede privada pelas configurações do Windows.

O pacote é dependente dos runtimes do Windows listados acima. Para uso local existente, os atalhos `Iniciar-StreemuPlay.cmd` e `Abrir-StreemuPlay.cmd` usam `dist/StreemuPlay`; publicar em outra pasta não atualiza esses atalhos automaticamente.

Abra `Central-StreemuPlay.cmd`, execute o auxiliar com `--open-hub`, use o item da bandeja ou **Configurações do PC** no launcher: a Central abre dentro do app e funciona com o controle. Sem WebView2, ou se ela não abrir ali, a Central abre no navegador do PC. Para a versão web de recuperação (exige mouse e teclado), use `--open-hub-web` ou **Central no navegador (recuperação)** na bandeja; ela tem sessão local independente do controle e do vínculo da TV, deve ser aberta novamente após reiniciar o auxiliar e não exige novo pareamento.

Em **Pastas e busca**, adicione pastas locais, ative ou pause a descoberta Steam e escolha busca automática a cada 1, 5, 15 ou 30 minutos. A rotina procura na pasta escolhida e nas instalações filhas, com deduplicação por instalação/processo; durante um jogo ou abertura pendente, aguarda outra oportunidade. A busca não executa jogos. Pastas indisponíveis e exclusões aparecem no resultado da busca. **Gerenciar** permite conferir arquivos, renomear, ocultar/reexibir e corrigir o caminho de um cadastro local, preservando identidade, ficha e artes. **Adicionar jogo** aceita executável direto, conteúdo Eglantine suportado e imagens locais opcionais, ou uma ficha JSON existente.

Preferências ficam em `library/settings.json`, separadas do catálogo e dos jogos. Cadastro e preferências mantêm reserva `.bak`; uma leitura inválida pode recuperar a última gravação confirmada. Remover uma pasta da busca ou ocultar um jogo preserva seus arquivos e saves. Alterar a busca exige que não haja jogo aberto.

Em **Adicionar jogo**, digitar o nome busca fichas na Steam e na Wikipédia/Wikidata, incluindo jogos de console. A lista prioriza edições do mesmo título com capa própria e ano em destaque (por exemplo, Zelda de 1998/2026 ou Resident Evil 4 de 2005/2023), elimina DLCs/trilhas sonoras e une a mesma edição entre fontes somente quando há vínculo público comprovado; escolher uma ficha abre a prévia com fundo quando disponível e preenche descrição, desenvolvedores, editoras e gêneros. O nome na biblioteca continua personalizável. **Informações, conteúdo e imagens** permite revisar os dados e substituir imagens por arquivos locais; **Usar cadastro manual** permite cadastrar qualquer título mesmo sem resultado público. A escolha da ficha nunca altera o executável ou autoriza abrir o jogo.

O auxiliar consulta as fontes, identifica as requisições e guarda dados/imagens em `library/catalog-search`, com cache de busca por seis horas, limite de consultas guardadas e entradas, cancelamento de respostas antigas e recuperação parcial quando uma fonte falha. As imagens selecionadas são copiadas para o cadastro local, preservando a fonte; PC/TV recebem as artes pela biblioteca compartilhada. A cobertura, os campos e a resolução das imagens dependem das fontes: nenhum catálogo garante todos os jogos, e a indexação não acrescenta compatibilidade com outros emuladores. APIs: [MediaWiki](https://www.mediawiki.org/wiki/API:Main_page) e [propriedades de jogos do Wikidata](https://www.wikidata.org/wiki/Wikidata:WikiProject_Video_games/Properties).

Para escolher fundos, use **Adicionar jogo → Buscar fundos em alta resolução** ou **Biblioteca → Gerenciar → Escolher fundo**. A galeria reúne Wallhaven, imagens da Steam para a ficha vinculada e Wikimedia Commons quando disponíveis; oferece mais páginas, miniaturas, resolução, prévia e link para a fonte. Só lista imagens horizontais a partir de 1920×1080, com filtro SFW no Wallhaven. A escolha é explícita: uma busca pelo nome pode incluir fan art e imagens de outras edições.

O fundo escolhido fica salvo no PC em `library/wallpapers`, separado dos metadados, das artes automáticas e dos arquivos do jogo. Imagens são ajustadas até 3840×2160, sem ampliação; miniaturas têm até 600×338. O launcher PC/TV recebe a mesma escolha pelo auxiliar, inclusive offline. **Restaurar fundo automático** volta à arte anterior; mudar o fundo não altera o executável, nome ou pareamento. Créditos/licença disponíveis na fonte são preservados. Fontes: [Wallhaven](https://wallhaven.cc/help/api) e [Wikimedia Imageinfo](https://www.mediawiki.org/wiki/API:Imageinfo).

## Usar na TV

App web Tizen 6.0+; validação física anterior em Tizen 9.0. Mantenha PC e TV na mesma LAN. Instale Tizen Studio/TV Extension e configure **localmente** um perfil de assinatura autorizado para sua TV.

```powershell
python scripts/Obter-Motor.py
powershell -NoProfile -File scripts/Empacotar-TV.ps1 -StageOnly
powershell -NoProfile -File scripts/Empacotar-TV.ps1 -TizenCli 'C:\tizen-studio\tools\ide\bin\tizen.bat' -SigningProfile 'SEU_PERFIL_LOCAL'
python scripts/Verificar-Pacote.py
```

`StageOnly` prepara arquivos sem assinatura. A CLI gera `outputs/StreemuPlay.wgt`; instalação na TV é uma etapa separada pela CLI Tizen. Atualizações de um app existente devem conservar identidade de aplicação e certificado de autor. Não substitua o certificado de uma instalação já pareada.

Para preservar um WGT anterior, use `-OutputDirectory outputs/tizen-0.15.0` no empacotador e `--package outputs/tizen-0.15.0/StreemuPlay.wgt` no verificador.

No primeiro uso, abra `http://127.0.0.1:47831` no PC, gere o código e conecte a TV. Novo pareamento substitui a chave anterior; use **Recuperar conexão** na própria TV para vínculos existentes. O painel PC utiliza autenticação local independente.

## Controles

- Samsung: setas, OK e Voltar; Home continua disponível.
- DualSense: D-pad/analógico esquerdo navega; X confirma; círculo volta uma camada.
- Create + Options por 1 s abre/oculta o painel PC. Duplo toque no microfone também funciona quando o relatório USB/Bluetooth fornece esse botão.
- Durante uma sessão, microfone por 1,5 s alterna mouse. Deslizar o touchpad move; pressionar faz clique esquerdo; pressionar com dois dedos faz clique direito. Toque leve não clica.
- Bluetooth básico pode omitir microfone/coordenadas. Não há controle virtual ou modo exclusivo. O painel exige foco e soltura dos botões; jogos que recebem input em segundo plano ainda podem reagir.

Monitores começam em **Ligados** quando não há escolha anterior. O auxiliar guarda a última escolha, inclusive **Desligados**, para as próximas sessões e inicializações do Windows, com gravação atômica e cópia de reserva. Guardar essa escolha sem jogo não altera as telas naquele momento.

## Arquitetura e desenvolvimento

| Módulo | Responsabilidade |
| --- | --- |
| `src/StreemuPlay.Core` | Contratos e estado normalizado dos controles, DualSense, gestos, atalhos, repetição e soltura; sem chamadas ao Windows. |
| `src/StreemuPlay.Platform.Windows` | HID compartilhado e saída de mouse Windows; depende apenas do núcleo. |
| `src/StreemuPlay.Host` | Executável Windows, API autenticada, biblioteca, sessão, telas/áudio e WebView2/DWM. |
| `tv` | Uma interface usada pelo WGT Tizen e pelo executável PC. `platform.js` e `presentation.js` isolam efeitos de plataforma; política de stream separada do motor. |
| `tests` | Núcleo portátil, integração do auxiliar simulado e regressões da UI. |

[Arquitetura](docs/ARQUITETURA.md) · [Adaptadores de controle](docs/CONTROLES.md) · [Desenvolvimento e validação](docs/DESENVOLVIMENTO.md)

Para integrar a base a um projeto já adaptado, use o [guia de migração 0.11.1 → 0.15](docs/MIGRACAO-0.15.md), o [contrato de integração do app TV](docs/INTEGRACAO-TV.md) e o [fluxo de atualizações compartilhadas](docs/ATUALIZACOES-COMPARTILHADAS.md). Há um [prompt para a IA do Henrique](docs/PROMPT-HENRIQUE-0.15.md) e um [modelo de estado da integração](docs/ESTADO-DERIVADO-MODELO.md). O fluxo atual recebe código por Git e exige integração/testes; não instala atualizações automaticamente.

## Dados e distribuição

Jogos locais fora da raiz descoberta podem ser cadastrados sem executar o jogo:

```powershell
.\StreemuPlay.Host.exe --import-local-game 'C:\Fichas\aventura.json'
```

O cadastro aceita um executável direto, dentro do diretório de trabalho, sem argumentos. O arquivo JSON contém caminhos da instalação e uma ficha visual independente:

Para uma instalação Eglantine existente, a ficha também pode informar `ContentPath` com o caminho absoluto do ExeFS `main`, acompanhado de `main.npdm`, ou de um contêiner `.nup`. Para NUP, o cadastro confere cabeçalho, limites/tamanho e hash da tabela de arquivos, sem extrair o jogo. Esse modo inicia o conteúdo em tela cheia (`-f -g`) sem Shell e identifica o processo pelo caminho exato do conteúdo. Argumentos arbitrários continuam recusados; o cadastro não inclui arquivos do jogo ou do emulador.

Ao trocar a pasta de uma instalação local já cadastrada, `--replace-local-game ID_EXISTENTE ficha.json` mantém a identidade, capa, nome personalizado e seleção. A substituição exige um único cadastro anterior do mesmo título e recusa conflito com outra instalação. O identificador fica apenas no cadastro interno; não é mostrado na biblioteca. Reimportar a nova instalação também conserva essa identidade. A operação não remove executáveis ou saves das versões antigas.

```json
{
  "Executable": "D:\\Jogos\\Aventura\\aventura.exe",
  "WorkingDirectory": "D:\\Jogos\\Aventura",
  "Metadata": {
    "StoreId": null,
    "Source": "local",
    "Title": "Minha aventura",
    "Year": 2023,
    "Developers": [],
    "Genres": ["Aventura"],
    "SourceUrl": "https://example.com/jogo",
    "Description": "Descrição do jogo em português.",
    "Language": "Textos em português brasileiro",
    "Artwork": {
      "Cover": "capa.jpg",
      "Backdrop": "fundo.jpg",
      "CoverSourceUrl": "https://example.com/jogo/capa.jpg",
      "BackdropSourceUrl": "https://example.com/jogo/fundo.jpg"
    }
  }
}
```

As imagens são relativas à pasta da ficha ou caminhos absolutos. O importador copia somente as artes para o armazenamento privado, reduzindo a capa até 480×720 e o fundo até 1600×900, sem ampliação; o ícone vem do executável. Guarda cadastro em `library/local-games.json`, originais reduzidos em `library/imports` e artes servidas em `library/art`, com atribuição. Nenhum arquivo do jogo é copiado ou alterado. Reimportar a mesma instalação atualiza a ficha sem duplicar; o nome personalizado permanece em `library/catalog.json`. As fichas Steam existentes continuam compatíveis.

Depois de importar pela CLI, use **Configurações → Buscar jogos instalados**, aguarde a busca automática ou reinicie o auxiliar, com os jogos fechados. A Central atualiza a biblioteca imediatamente ao salvar. PC/TV recebem a mesma ficha e artes pelo auxiliar; a UI exibe descrição/idioma e permite personalizar o nome. Fichas locais não são associadas à busca Steam. A importação não instala o auxiliar nem atualiza o app da TV. `STREEMUPLAY_IMPORT_DATA` permite importar para uma pasta isolada de teste.

Pareamento, recuperação, snapshots e cache ficam em `%LOCALAPPDATA%/StreemuPlay`, fora do Git/WGT. Nunca exponha a API à Internet; ela usa HTTP/HMAC em LAN confiável. Encerrar pede confirmação; forçar exige confirmar possível perda de progresso. Telas/áudio são restaurados ao terminar a sessão.

O runtime Moonlight compilado é baixado separadamente da versão oficial 1.19.0 e conferido com SHA-256; não entra no Git. `Obter-Motor.py --wgt caminho/Moonlight.wgt` permite usar uma cópia oficial local. Código GPL-3.0; avisos e condições dos componentes em [THIRD_PARTY.md](THIRD_PARTY.md) e [LICENSE](LICENSE). O CI verifica build/testes e prepara o executável sem instalar ou publicar pacotes binários.
