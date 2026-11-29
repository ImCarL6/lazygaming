// Nome antigo (LazyGaming): nenhum arquivo versionado pode usá-lo, nem no nome nem no conteúdo, fora de uma lista explícita.
// Cada item da lista é um arquivo + um texto exato + quantas ocorrências do nome antigo ele cobre + o motivo. Nunca uma pasta
// inteira nem um arquivo inteiro: um uso novo do nome antigo (ou um item que deixou de existir ou mudou de quantidade) falha.
// Padrões: lazy gam (com ou sem separador), LazyGame01, X-LG-, LG_X, LGNome e o prefixo lg-. "LG TV" (marca da TV) não conta.
// Arquivos isentos: documentos históricos da 0.15, o documento da migração (que lista os nomes antigos) e este teste.
import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';
import {cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {dirname, join, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const EXEMPT = new Set(['docs/MIGRACAO-0.15.md', 'docs/PROMPT-HENRIQUE-0.15.md', 'docs/MIGRACAO-STREEMUPLAY.md', 'tests/nome-antigo.mjs']);
const PATTERNS = [/lazy[ _-]?gam/gi, /LazyGame01/g, /X-LG-/g, /\bLG_[A-Z]/g, /\bLG[A-Z][a-z]/g, /\blg-/g];

// Lista permitida. [arquivo, texto exato, ocorrências cobertas, motivo]. Ordem: o primeiro texto que cobre a ocorrência vale.
const ALLOW = [];
const allow = (file, reason, ...items) => { for (const [text, count] of items) ALLOW.push({file, text, count, reason}); };
const MIGRA = 'reconhece o produto anterior (LazyGaming) para migrar/limpar, concentrado aqui';
const TESTA = 'fixture do produto anterior para testar a migração em raiz isolada';
const DOC = 'documenta a migração a partir do produto anterior (LazyGaming)';
const TEMP = 'exceção temporária documentada em docs/MIGRACAO-STREEMUPLAY.md: o id do app Tizen e a origem não mudam nesta etapa';

// ALLOW_ENTRIES
allow('README.md', DOC, ['*Antes chamado LazyGaming.*', 1], ['(antes LazyGaming)', 1]);
allow('README.md', TEMP, ['LazyGame01.LazyGaming', 2], ['lazygaming.local', 1]);
allow('CONTRIBUTING.md', DOC, ['nome anterior (LazyGaming)', 1]);
allow('docs/ARQUITETURA.md', DOC, ['anterior (LazyGaming)', 1], ['%LOCALAPPDATA%\\LazyGaming', 1], ['aceita `X-SP-*` e `X-LG-*`', 1]);
allow('docs/ARQUITETURA.md', TEMP, ['origem `lazygaming.local`', 1]);
allow('docs/INTEGRACAO-TV.md', 'prefixo de cabeçalho do app da TV 0.28.x, que o PC ainda aceita', ['`X-LG-Time`', 1], ['`X-LG-Nonce`', 1], ['`X-LG-Signature`', 1], ['`X-LG-Client`', 1], ['prefixo `X-LG-`', 1], ['`X-LG-*`', 1]);
allow('docs/INTEGRACAO-TV.md', DOC, ['produto anterior, LazyGaming', 1]);
allow('docs/INTEGRACAO-TV.md', 'chave de armazenamento do app da TV 0.28.x, migrada por tv/storage-migration.js', ['`lazygaming`', 1], ['`lazygaming-recovery`', 1], ['`lazygaming-hdmi`', 1], ['`lazygaming-diagnostic-queue`', 1], ['`lg-stream-identity`', 1], ['`lg-stream-settings`', 1], ['`lg-reopen`', 1]);
allow('docs/INTEGRACAO-TV.md', TEMP, ['LazyGame01.LazyGaming', 2], ['https://lazygaming.local', 1]);
allow('docs/PC-PARA-AMIGOS.md', DOC, ['do LazyGaming (0.28.x)', 2], ['O produto antes se chamava LazyGaming', 1], ['Programs\\LazyGaming', 1], ['`LazyGaming.Host.exe`', 1]);
allow('docs/PLANO-PONTE-STREEMU.md', DOC, ['renomeada de `LazyGaming`', 1], ['feito como LazyGaming', 1], ['`%LOCALAPPDATA%\\LazyGaming`', 1]);
allow('docs/PLANO-PONTE-STREEMU.md', TEMP, ['LazyGame01.LazyGaming', 2]);
allow('scripts/Atualizar-PC.ps1', 'aceita a instalação anterior (produto LazyGaming 0.28.x) e o executável antigo para não rodar duas versões', ["'LazyGaming'", 2], ["'LazyGaming.Host.exe'", 2], ['produto LazyGaming (0.28.x)', 1], ['o LazyGaming.Host.exe sai', 1]);
allow('scripts/Configurar-Pokopia.py', 'remove sobra de gravação interrompida da versão anterior', ["'.lazygaming.tmp'", 1]);
allow('scripts/Desinstalar-StreemuPlay.ps1', MIGRA, ["$Old = 'LazyGaming'", 1]);
allow('scripts/Empacotar-TV.ps1', 'variável de ambiente do nome anterior, aceita só como alternativa a STREEMUPLAY_*', ['$env:LAZYGAMING_TIZEN_CLI', 1], ['$env:LAZYGAMING_TIZEN_PROFILE', 1], ['LAZYGAMING_*: nome anterior', 1]);
allow('scripts/Iniciar-Auxiliar-Oculto.ps1', 'um auxiliar do produto anterior também conta como aberto (duas versões nunca juntas)', ["'LazyGaming.Host.exe'", 2], ['(LazyGaming.Host.exe, de qualquer pasta)', 1]);
allow('scripts/Instalar-StreemuPlay.ps1', MIGRA, ["$Old = 'LazyGaming'", 1], ['(LazyGaming, 0.28.x)', 1]);
allow('scripts/Limpar-Projeto.ps1', 'materiais já gerados com o nome anterior continuam protegidos da limpeza', ["'Sons do LazyGaming'", 1], ["'Sons do LazyGaming.zip'", 1], ["'exportar-sons-lazygaming.py'", 1], ['(LazyGaming)', 1]);
allow('scripts/Limpar-Projeto.ps1', 'instalador publicado 0.28.4 (nome do arquivo da release já distribuída)', ["'LazyGaming-Setup-0.28.4.exe'", 2], ["'LazyGaming-Setup-0.28.4.exe.sha256'", 1]);
allow('scripts/Recuperar-Conexao.ps1', 'pasta de dados ainda não migrada e auxiliar do produto anterior (duas versões nunca juntas)', ["'LazyGaming'", 1], ["Name='LazyGaming.Host.exe'", 2]);
allow('src/StreemuPlay.Host/AppPaths.cs', MIGRA, ['(%LOCALAPPDATA%\\LazyGaming)', 1]);
allow('src/StreemuPlay.Host/DataMigration.cs', MIGRA, ['%LOCALAPPDATA%\\LazyGaming para', 1]);
allow('src/StreemuPlay.Host/HostStartup.cs', MIGRA, ['(LazyGaming.Host)', 1]);
allow('src/StreemuPlay.Host/LegacyNames.cs', MIGRA, ['".lazygaming.bak"', 1], ['".lazygaming.tmp"', 1], ['"LAZYGAMING_"', 1], ['"LazyGaming"', 1], ['"lazygaming-pc"', 1], ['"reframework-before-lazygaming.txt"', 1], ['LAZYGAMING_* continua', 1], ['tenta LAZYGAMING_X', 1], ['LazyGaming-run-*.zip antes', 1]);
allow('src/StreemuPlay.Host/RuntimeDiagnostics.cs', MIGRA, ['(LazyGaming-run-*.zip)', 1]);
allow('src/StreemuPlay.Host/Streemu/StreemuKeys.cs', 'entropia DPAPI da ponte com o Streemu: trocar torna ilegível o streemu-ponte.dat já gravado (não é um nome)', ['"LazyGaming.StreemuPonte.v1"', 1]);
allow('src/StreemuPlay.Host/TvInstaller.cs', TEMP, ['"LazyGame01.LazyGaming"', 2]);
allow('src/StreemuPlay.Host/WireHeaders.cs', 'o app da TV 0.28.x ainda envia X-LG-*; o PC aceita os dois prefixos', ['"X-LG-"', 1], ['X-LG-*', 2]);
allow('tests/Host.Tests/MigrationTests.cs', TESTA, ['"LAZYGAMING_*', 1], ['"X-LG-*', 1], ['(LazyGaming)', 1], ['IsHostProcess("LazyGaming.Host")', 1], ['["LAZYGAMING_PORT"]', 1]);
allow('tests/Host.Tests/TvInstallerTests.cs', TEMP, ['LazyGame01.LazyGaming', 8]);
allow('tests/brand.mjs', TEMP, ['id="LazyGame01.LazyGaming"', 2]);
allow('tests/brand.mjs', 'o campo "former" da marca é o nome anterior; e o id Tizen antigo no regex dos literais técnicos', ["'LazyGaming'", 1], ['LazyGame01\\.StreemuPlay', 1]);
allow('tests/installer-migration.ps1', TESTA, ['lazygaming-pc', 8], ['lazygaming-dev.exe', 2], ["'LazyGaming'", 2], ['(LazyGaming)', 1], ['LazyGaming.Host.exe', 2], ['Programs\\LazyGaming', 1], ['\\lazygaming\\dist\\LazyGaming\\LazyGaming.Host.exe', 2]);
allow('tests/integration.mjs', 'o app da TV 0.28.x ainda envia X-LG-*; a API real tem de aceitá-lo', ['X-LG-*', 2]);
allow('tests/pc-update.ps1', TESTA, ["'LazyGaming'", 3], ["'LazyGaming.Host.exe'", 4], ["'LazyGaming.backup-*'", 1], ["'Programs\\LazyGaming'", 1], ['(LazyGaming)', 1], ['produto LazyGaming', 1]);
allow('tests/uninstaller.ps1', TESTA, ['lazygaming-pc', 6], ['lazygaming-dev.exe', 2], ["'LazyGaming'", 2], ['$run.LazyGaming', 1], ['LazyGaming.lnk', 4], ['StartMenu\\LazyGaming', 3], ['(LazyGaming)', 1]);
allow('tv/brand.js', 'campo "former" da marca (nome anterior, só para exibir "antes chamado")', ["'LazyGaming'", 1]);
allow('tv/config.xml', TEMP, ['id="https://lazygaming.local/app"', 1], ['package="LazyGame01"', 1], ['id="LazyGame01.LazyGaming"', 2]);
allow('tv/storage-migration.js', 'chave de armazenamento do navegador da versão anterior, lida só para migrar', ["'lazygaming'", 1], ["'lazygaming-recovery'", 1], ["'lazygaming-hdmi'", 1], ["'lazygaming-diagnostic-queue'", 1], ["'lg-stream-identity'", 1], ["'lg-stream-settings'", 1], ["'lg-reopen'", 1]);
allow('tv/storage-migration.js', DOC, ['(LazyGaming)', 1]);

// Intervalos [início, fim) das ocorrências numa linha, já fundidos.
function spans(line) {
  const found = [];
  for (const pattern of PATTERNS) { pattern.lastIndex = 0; for (const m of line.matchAll(pattern)) found.push([m.index, m.index + m[0].length]); }
  found.sort((a, b) => a[0] - b[0] || b[1] - a[1]);
  const merged = [];
  for (const span of found) { const last = merged[merged.length - 1]; if (last && span[0] < last[1]) last[1] = Math.max(last[1], span[1]); else merged.push([...span]); }
  return merged;
}
const hits = text => PATTERNS.some(pattern => { pattern.lastIndex = 0; return pattern.test(text); });

// Confere um conjunto de arquivos (lista de caminhos relativos, leitor de texto) contra a lista; devolve os problemas.
function check(files, read, allowList = ALLOW) {
  const problems = [], used = allowList.map(() => 0);
  for (const item of allowList) {
    if (!item.file || !item.text || !item.reason || !Number.isInteger(item.count) || item.count < 1) problems.push(`item da lista incompleto: ${JSON.stringify(item)}`);
    else if (item.text.length < 6 || item.text === item.file || /[*]$/.test(item.file) || item.file.endsWith('/')) problems.push(`item largo demais (texto ou arquivo): ${item.file} / ${item.text}`);
  }
  for (const file of files) {
    if (EXEMPT.has(file)) continue;
    if (hits(file)) problems.push(`${file}: o nome do arquivo usa o nome antigo`);
    const content = read(file); if (content === null) continue;
    content.split('\n').forEach((line, index) => {
      for (const [start, end] of spans(line)) {
        const owner = allowList.findIndex(item => item.file === file && item.text && [...line.matchAll(new RegExp(item.text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'g'))].some(m => m.index <= start && end <= m.index + item.text.length));
        if (owner < 0) problems.push(`${file}:${index + 1}: nome antigo fora da lista: ${line.trim().slice(0, 110)}`); else used[owner]++;
      }
    });
  }
  const present = new Set(files);
  allowList.forEach((item, i) => {
    if (!present.has(item.file)) problems.push(`item da lista de arquivo inexistente: ${item.file} / ${item.text}`);
    else if (used[i] !== item.count) problems.push(`item da lista com ${used[i]} ocorrência(s) em vez de ${item.count}: ${item.file} / ${item.text}`);
  });
  return problems;
}

const isBinary = buffer => buffer.includes(0);
function reader(base) { return file => { const path = join(base, file); if (!existsSync(path)) return null; const buffer = readFileSync(path); return isBinary(buffer) ? null : buffer.toString('utf8'); }; }
const tracked = base => execFileSync('git', ['ls-files', '-z'], {cwd: base, encoding: 'utf8', maxBuffer: 1 << 28}).split('\0').filter(Boolean);

if (process.argv.includes('--listar')) {
  const counts = new Map();
  for (const file of tracked(root)) { if (EXEMPT.has(file)) continue; const text = reader(root)(file); if (text === null) continue;
    text.split('\n').forEach((line, i) => { for (const [s, e] of spans(line)) { const left = line.slice(0, s).match(/\S*$/)[0], right = line.slice(e).match(/^\S*/)[0]; const k = `${file}\t${left}${line.slice(s, e)}${right}`; counts.set(k, (counts.get(k) || 0) + 1); } }); }
  for (const [k, n] of counts) console.log(n + '\t' + k);
  process.exit(0);
}

// 1. O repositório de verdade.
const files = tracked(root);
const problems = check(files, reader(root));
assert.deepEqual(problems, [], 'nome antigo fora da lista permitida:\n' + problems.join('\n'));

// 2. Provas de que a checagem falha. Cópia temporária dos arquivos versionados; nada do repositório é alterado.
const scratch = mkdtempSync(join(tmpdir(), 'sp-nome-antigo-'));
try {
  const copy = join(scratch, 'copia');
  for (const file of files) { const target = join(copy, file); mkdirSync(dirname(target), {recursive: true}); cpSync(join(root, file), target); }
  assert.deepEqual(check(files, reader(copy)), [], 'a cópia temporária passa como o original');
  const expectFail = (label, list, readFile, pattern) => { const result = check(list, readFile); assert.ok(result.some(p => pattern.test(p)), `${label}: esperava falha ${pattern}, veio ${JSON.stringify(result.slice(0, 3))}`); };
  const lastScript = files.find(f => f === 'scripts/Instalar-StreemuPlay.ps1');
  // 2a. Um uso novo do nome antigo num arquivo versionado.
  const target = join(copy, lastScript); const original = readFileSync(target, 'utf8');
  writeFileSync(target, original + '\n# novo uso: LazyGaming.Host.exe\n');
  expectFail('uso novo', files, reader(copy), /Instalar-StreemuPlay\.ps1:\d+: nome antigo fora da lista/);
  writeFileSync(target, original + '\n$cabecalho = "X-LG-Time"\n');
  expectFail('cabeçalho antigo novo', files, reader(copy), /Instalar-StreemuPlay\.ps1:\d+: nome antigo fora da lista/);
  writeFileSync(target, original + '\nvar chave = "lg-nova-chave";\n');
  expectFail('prefixo lg- novo', files, reader(copy), /nome antigo fora da lista/);
  writeFileSync(target, original + '\nvar x = LGBrand;\n');
  expectFail('LGNome novo', files, reader(copy), /nome antigo fora da lista/);
  writeFileSync(target, original + '\n# a TV da LG TV continua permitida\n');
  assert.deepEqual(check(files, reader(copy)), [], '"LG TV" não conta');
  writeFileSync(target, original);
  // 2b. Um uso novo num arquivo que já tem itens na lista (mesmo texto permitido, quantidade a mais).
  const known = ALLOW.find(item => item.file !== 'tests/nome-antigo.mjs' && files.includes(item.file));
  const knownPath = join(copy, known.file); const knownOriginal = readFileSync(knownPath, 'utf8');
  writeFileSync(knownPath, knownOriginal + '\n' + known.text + '\n');
  expectFail('mais uma ocorrência do mesmo texto', files, reader(copy), /ocorrência\(s\) em vez de/);
  writeFileSync(knownPath, knownOriginal);
  // 2c. Nome de arquivo novo.
  writeFileSync(join(copy, 'notas-lazygaming.txt'), 'sem conteúdo');
  expectFail('nome de arquivo', [...files, 'notas-lazygaming.txt'], reader(copy), /o nome do arquivo usa o nome antigo/);
  // 2d. Itens da lista que não existem ou que são largos demais.
  const extra = item => check(files, reader(copy), [...ALLOW, item]);
  const flaws = (label, list, pattern) => assert.ok(list.some(p => pattern.test(p)), `${label}: ${JSON.stringify(list.slice(0, 3))}`);
  flaws('item de arquivo inexistente', extra({file: 'nao/existe.txt', text: 'LazyGaming', count: 1, reason: 'teste'}), /arquivo inexistente/);
  flaws('item com texto que não existe mais', extra({file: known.file, text: 'texto-que-nao-existe-LazyGaming', count: 1, reason: 'teste'}), /ocorrência\(s\) em vez de/);
  flaws('item sem motivo', extra({file: known.file, text: known.text, count: 1, reason: ''}), /incompleto/);
  flaws('item que cobre pasta inteira', extra({file: 'scripts/', text: 'LazyGaming', count: 1, reason: 'teste'}), /largo demais/);
  flaws('item que cobre o arquivo inteiro', extra({file: 'README.md', text: 'README.md', count: 1, reason: 'teste'}), /largo demais/);
} catch (error) { rmSync(scratch, {recursive: true, force: true}); throw error; }
rmSync(scratch, {recursive: true, force: true});
console.log('PASS: nenhum uso do nome antigo fora da lista explícita; a checagem falha com uso novo, quantidade diferente e item inexistente.');
