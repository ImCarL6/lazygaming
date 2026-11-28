# Contribuindo

LazyGaming é o nome do protótipo e deve permanecer nos identificadores técnicos existentes.

## Organização

- `src/`: módulos .NET do núcleo, plataforma Windows e auxiliar.
- `tv/`: interface compartilhada e integração Tizen.
- `tests/`: verificações automatizadas e regressões.
- `scripts/`: validação, empacotamento e operações locais.
- `docs/`: arquitetura, desenvolvimento e estado operacional.

## Fluxo de contribuição

Comece de `main` para trabalho novo. Use uma branch curta, como `feat/descricao`, `fix/descricao` ou `docs/descricao`, e abra um pull request para integrar. Faça commits focados (`feat`, `fix`, `test`, `docs` ou `chore`); esse formato é uma convenção útil, não uma validação obrigatória.

A branch histórica `pc-0.23-amigos` acumulou o trabalho publicado até 0.28.4; a preparação local de 0.28.5 aguarda commit. A consolidação na `main` deve preservar os commits existentes e passar pelo CI. Depois da integração, comece novas tarefas em branches curtas a partir da `main`; não mantenha duas linhas permanentes para o mesmo produto. Não reescreva tags publicadas.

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
