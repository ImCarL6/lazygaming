# Contribuindo

O nome visível do produto é "Streemu Play" (com espaço) e o técnico é `StreemuPlay`, usado em solução, namespaces, executável, pastas e chaves. O nome anterior (LazyGaming) só pode aparecer onde a migração precisa reconhecê-lo (`LegacyNames.cs`, `$Old` dos scripts de instalação, `tv/storage-migration.js`) ou em itens da lista de `tests/nome-antigo.mjs`, cada um com motivo; um uso novo faz o teste falhar. Texto visível para a pessoa vem de `Brand` (C#), `SPBrand` (TV) ou `$Brand` (scripts). Mudar identificador que a instalação de alguém já guarda (pasta, chave de registro, chave de armazenamento, cabeçalho) exige migração e teste; veja `docs/MIGRACAO-STREEMUPLAY.md`.

## Organização

- `src/`: módulos .NET do núcleo, plataforma Windows e auxiliar.
- `tv/`: interface compartilhada e integração Tizen.
- `tests/`: verificações automatizadas e regressões.
- `scripts/`: validação, empacotamento e operações locais.
- `docs/`: arquitetura, desenvolvimento e estado operacional.

## Fluxo de contribuição

Comece de `main` para trabalho novo. Use uma branch curta, como `feat/descricao`, `fix/descricao` ou `docs/descricao`, e abra um pull request para integrar. Faça commits focados (`feat`, `fix`, `test`, `docs` ou `chore`); esse formato é uma convenção útil, não uma validação obrigatória.

A branch histórica `pc-0.23-amigos` acumulou o trabalho do launcher e a preparação de 0.28.5. Sua integração na `main` preserva os commits existentes e exige CI aprovado. Comece novas tarefas em branches curtas a partir da `main`; não mantenha duas linhas permanentes para o mesmo produto. Não reescreva tags publicadas.

## Configuração e validação

Requisitos: Windows, .NET SDK 10, Node.js 22+, Python 3.12+ e PowerShell. Na raiz do repositório, os comandos atuais são:

```powershell
python -m pip install -r requirements-dev.txt
python scripts/Obter-Motor.py
powershell -NoProfile -File scripts/Testar.ps1
powershell -NoProfile -File scripts/Publicar-PC.ps1
node scripts/Verificar-PC.mjs
powershell -NoProfile -File scripts/Empacotar-TV.ps1 -StageOnly
node scripts/Auditar-Git.mjs
```

`scripts/Testar.ps1` executa as verificações próprias do projeto; `dotnet test` não é o comando de teste deste repositório. A auditoria de Git examina apenas arquivos no índice (staged). Portanto, prepare os arquivos que deseja auditar antes de executá-la; ela não avalia automaticamente todo o diretório de trabalho.

Publicação local, assinatura, instalação e validação física são etapas distintas. Versões e tags são manuais e exigem revisão de consistência; um build, pacote ou tag não significa que uma versão foi publicada. Não inclua documentos operacionais privados ou dados locais: eles são ignorados por projeto. Não force sua inclusão com `git add -f`.
