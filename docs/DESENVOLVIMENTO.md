# Desenvolvimento e verificação

## Ambiente e comandos

Use Windows com SDK .NET 10, WebView2 Runtime, Node 22+, Python 3.12+ e PowerShell. `global.json` aceita a faixa de recursos mais recente do SDK 10.0. Dependências Python de desenvolvimento: `python -m pip install -r requirements-dev.txt`.

```powershell
dotnet restore StreemuPlay.slnx --packages outputs/nuget
powershell -NoProfile -File scripts/Testar.ps1
python scripts/Obter-Motor.py
powershell -NoProfile -File scripts/Publicar-PC.ps1
powershell -NoProfile -File scripts/Empacotar-TV.ps1 -StageOnly
```

Os testes do núcleo são portáveis: `dotnet run --project tests/Core.Tests`. O Host e os testes completos exigem Windows. O script usa build serial/compilador local para evitar dependência de servidor de compilação persistente; não modifica configurações globais.

`Testar.ps1` compila a solução, roda Core.Tests/Host.Tests e todos os testes `.mjs`, `.py` e `.ps1` na raiz de `tests`. Integrações HTTP iniciam auxiliares `--test` em portas próprias, usam dados/segredos temporários e processos simulados, encerrando os próprios filhos. Nenhum teste deve parear um navegador com o auxiliar de produção.

Para prévia visual, `--preview-library` usa porta 47832 e dados isolados (`STREEMUPLAY_PORT` muda porta e pasta). `--preview-samsung` (só com prévia/teste) simula uma TV Samsung conectada e inativa para conferir a etapa opcional da TV. Ela não inicia/encerra jogos reais nem muda telas/áudio. Não substitua build em uso; a publicação padrão em `outputs/pc-package` não toca `dist/StreemuPlay`.

Para conferir a recuperação de foco com WebView2 real, execute `dotnet run --project tests/NativeDesktopFixture -c Release -- --verify-opening-focus`. Esse teste abre janelas próprias, usa HTTP loopback na porta47835 e dados temporários, provoca perda tardia de foco e verifica recuperação na mesma abertura e cancelamento ao ocultar. Altera o foreground durante o teste; não inicia jogos nem usa pareamento/dados de produção. Core.Tests/Host.Tests também verificam a política de estabilidade, cancelamento por entrada manual, limites e soltura dos botões sem abrir janelas.

## Empacotamento

`Obter-Motor.py` baixa exclusivamente o Moonlight 1.19.0 oficial, confere SHA-256 fixado **antes** de extrair quatro arquivos de runtime e não executa código nem instala apps. Pode receber `--wgt` e `--destination`. Arquivos de runtime ficam ignorados no Git.

PC: `Publicar-PC.ps1` publica Release dependente dos runtimes Desktop/ASP.NET Core 10, copia a interface e licenças. Um pacote novo contém atalho local para `--open-launcher`; o auxiliar também pode ser iniciado com `--lan`. Não instala autostart. Verifique a pasta preparada antes de substituir uma versão em uso.

`--open-hub`/`Central-StreemuPlay.cmd` abrem a Central dentro do launcher (WebView2), com a web como alternativa; `--open-hub-web` abre direto a Central web (recuperação). A Central web usa as páginas `hub.html/css/js` e APIs `/api/hub` limitadas ao loopback. Um token descartável de um minuto cria cookie HttpOnly/SameSite próprio; alterações exigem origem exata. A sessão da Central não possui acesso aos endpoints de jogo/controle do launcher e não renova o pareamento da TV. `HubLibraryTests` cobre pastas, busca automática/adiamento durante jogo, gravações concorrentes, reserva e ausência da instalação; `hub-integration.mjs` cobre autenticação, origem, importação, ocultação e reparo sem executar jogos reais.

TV: `Empacotar-TV.ps1 -StageOnly` não exige CLI nem assinatura. Para gerar WGT, forneça `-TizenCli` e `-SigningProfile`, ou variáveis `STREEMUPLAY_TIZEN_CLI`/`STREEMUPLAY_TIZEN_PROFILE`. O perfil já deve existir localmente; senha/chaves não são argumentos do script. O script não instala o WGT na TV. `Verificar-Pacote.py` confere conteúdo/fontes, referências SHA-512, validade de certificados e assinaturas; isso não comprova instalação ou funcionamento físico.

## Como publicar uma versão

1. Suba o `<Version>` de `src/StreemuPlay.Host/StreemuPlay.Host.csproj`: é a **única fonte** da versão do PC (os User-Agents leem o assembly). O app da TV tem versão própria em `tv/config.xml`; divergir só gera aviso em `node scripts/Verificar-Versao.mjs`.
2. Faça o merge na `main` com a suíte verde.
3. Crie a tag `v<versão>` **a partir da `main`** (`v0.29.0` para `<Version>0.29.0</Version>`) e envie a tag. O workflow `.github/workflows/release.yml` confere que a tag é exatamente `v<versão do csproj>` e que o commit está em `origin/main`; senão falha. Depois audita o índice, obtém o motor com hash fixado, roda `Testar.ps1` inteiro e monta os arquivos com `scripts/Montar-Release.ps1`: `StreemuPlay-<versão>-win-x64.zip`, `StreemuPlay-Setup-<versão>.exe`, os dois `.sha256` e o `versao.json` (gerado por `scripts/Gerar-VersaoJson.ps1` a partir do `release.json` de dentro do ZIP).
4. O job `rascunho` (só em tag, com a única permissão de escrita, sem executar código do repositório) cria um **rascunho** de release com esses arquivos, usando só o `GITHUB_TOKEN`. Ele nunca publica nem sobrescreve uma release existente.
5. Uma pessoa confere o rascunho (arquivos, `.sha256`, `versao.json`), escreve as notas e **publica manualmente**. Só a publicação faz o atualizador dos usuários enxergar a versão.
6. A execução manual do workflow (`workflow_dispatch`) só gera os arquivos como artifact, sem rascunho nem release.

A suíte cobre o fluxo: `tests/release-pipeline.mjs` (workflow sempre rascunho, permissões mínimas, nada de `github.event` em `run`), `tests/release-versao.ps1` (`versao.json`), `Host.Tests` (atualizador contra servidor HTTP falso em loopback, sem internet) e `tests/installer-update.ps1` (instalador em modo `-Update`, só em `-Sandbox`). Para rodar o instalador ou o desinstalador em teste, defina `STREEMUPLAY_TESTE=1`: sem `-Sandbox` (ou `-Root` com `-SkipIntegration`) eles saem com código 97 sem tocar no perfil real; `tests/installer-guard.ps1` mantém essa trava.

## Git e CI

`node scripts/Auditar-Git.mjs` examina os bytes do **índice Git**: bloqueia caminhos privados/produtos de build e padrões conhecidos de chaves/tokens, sem imprimir conteúdo suspeito. É uma verificação complementar; revisar nomes e diff continua necessário.

README, arquitetura, controles e este guia são públicos. `AGENTS.md`, estado operacional, inventário da TV, diagnósticos pessoais, anexos, caches, backups, certificados e pareamentos permanecem locais/ignorados. Nunca usar `git add -f` nesses caminhos. Não colocar tokens em remotos ou argumentos.

CI Windows usa permissões somente de leitura: restaura dependências, audita o índice, obtém runtime com checksum, compila, executa testes isolados e verifica a publicação PC. Não instala, assina, distribui executáveis ou faz deploy. Uma execução verde remota é evidência distinta do teste local.

O CI roda uma vez por mudança: no pull request (não no push do branch) e no push da `main`. Tag não dispara o CI, porque o `release.yml` já roda a suíte inteira antes de montar o pacote. `tests/release-pipeline.mjs` trava esses gatilhos.

## Aceite antes de instalar esta reorganização

Conferir navegação PC/Samsung, microfone USB/BT completo, fallback Create+Options no BT básico, movimento e pressão de um/dois dedos, perda/retorno de foco, desconexão/reconexão, abertura/retorno e restauração de sessão Cabo/Stream. Jogos com entrada em background continuam sem isolamento universal. A execução física desta rodada é pendente até registro explícito no estado local.

Diagnóstico da instalação na TV, somente leitura (descobre a TV, confere Developer Mode/ferramentas/acesso e versão instalada, nunca instala): `StreemuPlay.Host.exe --tv-check [--tizen PASTA]`. Com `--package-to PASTA` só empacota e assina o WGT localmente pelo mesmo caminho da instalação automática.
