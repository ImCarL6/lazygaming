import assert from 'node:assert/strict';
import {readFileSync,mkdirSync,writeFileSync,rmSync,mkdtempSync} from 'node:fs';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
import {spawnSync} from 'node:child_process';

// Politica do fluxo de release: sempre rascunho, nunca publica, permissoes minimas, nada de evento do GitHub dentro de run.
const workflow = readFileSync('.github/workflows/release.yml', 'utf8').replace(/\r\n/g, '\n');
const lines = workflow.split('\n');
const code = lines.filter(l => !/^\s*#/.test(l)).join('\n');

// Gatilhos: tag v* e execucao manual; nada mais.
assert.match(code, /on:\n {2}push:\n {4}tags: \['v\*'\]\n {2}workflow_dispatch:/, 'so tag v* e workflow_dispatch');
assert.ok(!/pull_request|schedule:|branches:/.test(code), 'sem gatilho de PR, agenda ou branch');

// Permissoes: leitura no topo, escrita so no job que cria o rascunho.
assert.match(code, /^permissions:\n {2}contents: read$/m, 'permissoes do topo so de leitura');
const writes = [...code.matchAll(/contents: write/g)].length;
assert.equal(writes, 1, 'escrita em contents em um unico job');
const draftJob = code.slice(code.indexOf('  rascunho:'));
assert.match(draftJob, /contents: write/, 'a escrita fica no job do rascunho');
assert.match(draftJob, /if: startsWith\(github\.ref, 'refs\/tags\/'\)/, 'rascunho so em tag');
assert.ok(!/actions\/checkout/.test(draftJob), 'o job com escrita nao baixa nem executa codigo do repositorio');
assert.ok(!/: write/.test(code.split('  rascunho:')[0]), 'topo e job de build sem escrita');
assert.ok(!/(id-token|packages|pull-requests|issues|actions|deployments|pages): write/.test(code), 'nenhuma outra permissao de escrita');

// Sempre rascunho; nunca publica nem sobrescreve.
const create = [...code.matchAll(/gh release create[^\n]*(?:\\n[^\n]*)*/g)].map(m => m[0]);
assert.equal(create.length, 1, 'um unico gh release create');
assert.match(create[0], /--draft/, 'sempre --draft');
assert.match(create[0], /--verify-tag/, 'confere a tag');
assert.ok(!/--latest|--prerelease=false|gh release edit|gh release upload|--clobber|gh release delete|--draft=false|gh release publish/.test(code), 'nunca publica, edita, reenvia nem apaga');
assert.match(code, /gh release view "\$RELEASE_TAG"[\s\S]*exit 1/, 'recusa quando a release ja existe');

// Eventos do GitHub nunca entram direto em run: so por env.
const runBlocks = []; for (let i = 0; i < lines.length; i++) {
  const m = /^(\s*)run:\s*(.*)$/.exec(lines[i]); if (!m) continue;
  let text = m[2]; if (text === '|' || text === '>') { text = ''; for (let j = i + 1; j < lines.length && (lines[j].trim() === '' || lines[j].search(/\S/) > m[1].length); j++) text += lines[j] + '\n'; }
  runBlocks.push(text);
}
assert.ok(runBlocks.length >= 5, 'encontrou os comandos run');
for (const block of runBlocks) { assert.ok(!/\$\{\{\s*github\.event/.test(block), 'run sem ${{ github.event }}: ' + block.slice(0, 60)); assert.ok(!/\$\{\{/.test(block), 'run sem expressao ${{ }}: ' + block.slice(0, 60)); }
assert.match(code, /RELEASE_TAG: \$\{\{ github\.ref_name \}\}/, 'tag entra por env');
assert.match(code, /GH_TOKEN: \$\{\{ github\.token \}\}/, 'so o GITHUB_TOKEN');
assert.ok(!/secrets\./.test(code), 'sem segredos adicionais');

// Acoes fixadas e checkout sem credencial gravada.
// A organizacao exige SHA completo; a versao fica no comentario ao lado. Vale para os dois fluxos.
for (const file of ['release.yml', 'ci.yml']) {
  const uses = [...readFileSync('.github/workflows/' + file, 'utf8').matchAll(/^\s*(?:- )?uses:\s*(.+?)\s*$/gm)].map(m => m[1]);
  assert.ok(uses.length > 0, 'encontrou as acoes de ' + file);
  for (const use of uses) assert.match(use, /^actions\/[a-z-]+@[0-9a-f]{40} # v\d+$/, 'acao oficial fixada por SHA em ' + file + ': ' + use);
}
assert.match(code, /persist-credentials: false/, 'checkout sem persistir credencial');
assert.match(code, /concurrency:\n {2}group: release-/, 'concorrencia por ref');
assert.match(code, /node scripts\/Auditar-Git\.mjs/, 'auditoria antes de gerar');
assert.match(code, /scripts\/Obter-Motor\.py/, 'motor verificado');
assert.match(code, /\.\/scripts\/Testar\.ps1/, 'suite completa antes de gerar');
assert.match(code, /Verificar-Versao\.mjs --tag "\$env:RELEASE_TAG"/, 'tag conferida com a versao do projeto');
assert.match(code, /merge-base --is-ancestor HEAD refs\/remotes\/origin\/main/, 'commit da tag precisa estar na main');
assert.match(code, /Montar-Release\.ps1/, 'gera pacote, instalador e versao.json');
assert.ok(code.indexOf('Testar.ps1') < code.indexOf('Montar-Release.ps1'), 'testa antes de montar');
assert.match(code, /needs: build/, 'rascunho depende do build');
// ci.yml segue sem publicar nada.
const ci = readFileSync('.github/workflows/ci.yml', 'utf8'); assert.ok(!/gh release|contents: write/.test(ci), 'ci.yml nao publica');
// ci.yml: push so na main (branch testa pelo PR; tag ja e testada pelo release.yml). Evita rodar a suite duas ou mais vezes no mesmo commit.
const ciCode = ci.replace(/\r\n/g, '\n').split('\n').filter(l => !/^\s*#/.test(l)).join('\n');
assert.match(ciCode, /on:\n {2}push:\n {4}branches: \[main\]\n {2}pull_request:\n {2}workflow_dispatch:/, 'ci.yml: push so na main, PR e manual');
assert.ok(!/tags:/.test(ciCode), 'ci.yml nao roda em tag');

// Verificar-Versao.mjs: versao unica no csproj; tag errada bloqueia; TV divergente so avisa.
const root = mkdtempSync(join(tmpdir(), 'sp-version-'));
try {
  mkdirSync(join(root, 'src/StreemuPlay.Host'), {recursive: true}); mkdirSync(join(root, 'tv'), {recursive: true});
  writeFileSync(join(root, 'src/StreemuPlay.Host/StreemuPlay.Host.csproj'), '<Project><PropertyGroup><Version>1.4.2</Version></PropertyGroup></Project>');
  writeFileSync(join(root, 'tv/config.xml'), '<widget id="x" version="9.9.9"></widget>');
  const run = (...args) => spawnSync(process.execPath, ['scripts/Verificar-Versao.mjs', '--root', root, ...args], {encoding: 'utf8'});
  let r = run(); assert.equal(r.status, 0, r.stderr); assert.match(r.stdout, /1\.4\.2/); assert.match(r.stdout, /AVISO.*9\.9\.9/, 'TV divergente so avisa');
  r = run('--tag', 'v1.4.2'); assert.equal(r.status, 0, 'tag certa passa');
  for (const bad of ['1.4.2', 'v1.4.3', 'v1.4', 'v1.4.2-beta', 'V1.4.2', '']) { r = run('--tag', bad); assert.equal(r.status, 1, 'tag recusada: ' + bad); }
  r = run('--tag'); assert.equal(r.status, 1, 'tag sem valor e erro'); assert.match(r.stderr, /precisa de um valor/);
  r = spawnSync(process.execPath, ['scripts/Verificar-Versao.mjs', '--tag', '--root', root], {encoding: 'utf8'}); assert.equal(r.status, 1, 'outra opcao nao e valor da tag');
  writeFileSync(join(root, 'src/StreemuPlay.Host/StreemuPlay.Host.csproj'), '<Project><PropertyGroup><Version>x</Version></PropertyGroup></Project>');
  assert.equal(run().status, 1, 'csproj sem versao valida e erro');
  rmSync(join(root, 'tv'), {recursive: true}); writeFileSync(join(root, 'src/StreemuPlay.Host/StreemuPlay.Host.csproj'), '<Project><Version>1.4.2</Version></Project>');
  assert.equal(run().status, 0, 'sem config.xml da TV nao bloqueia');
} finally { rmSync(root, {recursive: true, force: true}); }
// A versao real do repositorio e a do assembly (User-Agents leem o assembly, nao um texto fixo).
const real = spawnSync(process.execPath, ['scripts/Verificar-Versao.mjs'], {encoding: 'utf8'}); assert.equal(real.status, 0, real.stderr);
for (const file of ['GameCatalog.cs', 'WallpaperCatalog.cs', 'Update/UpdateChecker.cs']) assert.match(readFileSync('src/StreemuPlay.Host/' + file, 'utf8'), /AppVersion\.CurrentText/, file + ' usa a versao do assembly');
// O ZIP publico de fontes so leva arquivos versionados, e os binarios nao levam o caminho da maquina.
const distribute = readFileSync('scripts/Distribuir-PC.ps1', 'utf8');
assert.match(distribute, /\$sourceFiles = @\(& git -C \$projectRoot -c core\.quotepath=off ls-files --cached\)/, 'fontes: so versionados, sem aspas em nomes com acento');
assert.match(distribute, /'Directory\.Build\.props'/, 'fontes incluem o Directory.Build.props');
assert.match(readFileSync('Directory.Build.props', 'utf8'), /<PathMap>/); assert.match(readFileSync('scripts/Publicar-PC.ps1', 'utf8'), /DebugType=none/);
// Verificar-Pacote.py espera tudo o que Empacotar-TV.ps1 copia.
const packed = /foreach \(\$name in @\(([^)]+)\)/.exec(readFileSync('scripts/Empacotar-TV.ps1', 'utf8'))[1].match(/'([^']+)'/g);
const expected = /^expected = \{(.+)\}$/m.exec(readFileSync('scripts/Verificar-Pacote.py', 'utf8').replace(/\r/g, ''))[1];
for (const name of packed) assert.ok(expected.includes(name), 'Verificar-Pacote.py espera ' + name);
console.log('PASS: release.yml (sempre rascunho, sem publicar, permissoes minimas, sem evento em run, acoes fixas) e Verificar-Versao.');
