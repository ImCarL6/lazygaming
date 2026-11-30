import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync, existsSync } from 'node:fs';

const read = file => readFileSync(file, 'utf8');
const html = read('tv/index.html'), app = read('tv/app.js');
const onDemand = ['ui-stack.js', 'ui-controls.js', 'keyboard.js', 'keyboard.css', 'file-browser.js', 'file-browser.css',
  'central.js', 'central-gallery.js', 'central-library.js', 'central-add.js', 'central-settings.js', 'central-control.js', 'central-system.js', 'central.css'];
const centralFiles = ['central', 'central-gallery', 'central-library', 'central-add', 'central-settings', 'central-control', 'central-system'];

// A TV não recebe a interface do controle: nada de referência estática no index.html, nem nas listas de pacote da TV.
for (const file of onDemand) {
  assert.ok(existsSync('tv/' + file), 'existe tv/' + file);
  assert.ok(!html.includes(file), `index.html não referencia ${file} (a TV quebraria sem o arquivo)`);
  for (const list of ['scripts/Empacotar-TV.ps1', 'scripts/Verificar-Pacote.py', 'src/StreemuPlay.Host/TvInstaller.cs']) assert.ok(!read(list).includes(file), `${list} não leva ${file}`);
}
assert.ok(read('src/StreemuPlay.Host/StreemuPlay.Host.csproj').includes('..\\..\\tv\\**\\*'), 'o PC leva a pasta tv inteira');
// Carregamento sob demanda: só depois de aceita a sessão da janela do PC.
const loader = app.slice(app.indexOf('function loadPcUi()'), app.indexOf('// Abre o teclado virtual'));
for (const file of onDemand) assert.ok(loader.includes("'" + file + "'"), 'app.js carrega ' + file + ' sob demanda');
assert.ok(/desktop-launcher'\); prepareLauncherSounds\(\); renderPadGlyphs\(null\); loadPcUi\(\);/.test(app), 'só a janela do PC chama loadPcUi');
assert.equal(app.split('loadPcUi()').length - 1, 5, 'loadPcUi aparece só na definição, na chamada do PC, no navegador de arquivos (pickPath), na Central (openCentral) e no Gerenciar este jogo');
// Fase 4: as telas de configuração entram depois da Central e do cadastro (central-settings registra a aba; as outras duas só somam seções a ela).
assert.ok(loader.indexOf("'central-add.js'") < loader.indexOf("'central-settings.js'") && loader.indexOf("'central-settings.js'") < loader.indexOf("'central-control.js'") && loader.indexOf("'central-control.js'") < loader.indexOf("'central-system.js'"), 'central-settings, central-control e central-system carregam nessa ordem');
assert.ok(/id="openPcSettings"/.test(html) && /id="manageGameSection"[^>]*hidden/.test(html) && /id="manageGame"/.test(html), 'os botões da fase 4 existem e o do jogo nasce escondido');
assert.ok(/\$\('manageGameSection'\)\) \$\('manageGameSection'\)\.hidden = false;/.test(app), 'o app mostra o Gerenciar este jogo só no bloco do PC');
assert.ok(/actions: \{\s*review: function \(\) \{ return window\.SPFirstRun \? window\.SPFirstRun\.start\(true\)/.test(app) && /tv: function \(\) \{ return window\.SPFirstRun \? window\.SPFirstRun\.openTv\(\)/.test(app), 'a Central chama a configuração inicial e o passo a passo da TV que já existem');
// L9: no launcher do PC, endereço e código saem da tela de conexão; a da TV continua igual (os campos existem e só o bloco do PC os esconde).
assert.ok(/\['addressRow', 'codeRow', 'find', 'pair'\]\.forEach\(function \(id\) \{ if \(\$\(id\)\) \$\(id\)\.hidden = true; \}\);/.test(app), 'o launcher do PC esconde endereço, código, buscar e conectar');
assert.ok(/async function openCentral\([^)]*\) \{\s*if \(!\(await loadPcUi\(\)\) \|\| typeof SPCentral === 'undefined'\) throw Error/.test(app), 'openCentral espera o carregamento e avisa se falhar');
// O prazo próprio da Central tem que valer de fato: `limit ||` precisa abranger a cadeia inteira de prazos (sem parênteses, qualquer limite virava 25 s).
assert.ok(/request\(base \+ path, \{ method: method, headers: \{ 'Content-Type': 'application\/json' \}, body: body \|\| undefined \}, limit \|\| \(\/launcher/.test(app), 'api(path, payload, limit) usa o limite pedido na janela do PC');
// A Central (biblioteca e cadastro) é só do PC: os botões ficam numa seção que a TV não mostra e o index.html não carrega nada dela.
assert.ok(/id="pcLibrarySection"[^>]*hidden/.test(html) && /id="openLibrary"/.test(html) && /id="openAddGame"/.test(html), 'a seção da Central nasce escondida');
assert.ok(/\$\('pcLibrarySection'\)\) \$\('pcLibrarySection'\)\.hidden = false;/.test(app), 'o app mostra a seção da Central só no bloco do PC');
// Navegador de pastas e arquivos (fase 2): as telas do PC o chamam por pickPath, que espera o carregamento sob demanda.
assert.ok(/async function pickPath\(options\) \{\s*if \(!\(await loadPcUi\(\)\)\) throw Error/.test(app), 'pickPath espera o carregamento e avisa se falhar');
for (const file of ['tv/advanced.js', 'tv/first-run.js']) { const text = read(file); assert.ok(text.includes('pickPath({ kind:') && !text.includes('/api/hub/pick'), file + ' escolhe pastas por pickPath'); }
// Os campos que abrem o teclado são só os dois pedidos (nome do jogo e busca da ficha), com título.
const fields = [...html.matchAll(/<input id="(\w+)"[^>]*data-keyboard="(\w+)"[^>]*data-keyboard-title="([^"]+)"/g)].map(m => [m[1], m[2], m[3]]);
assert.deepEqual(fields.map(f => f.slice(0, 2)), [['gameName', 'text'], ['metadataQuery', 'search']]);
assert.ok(fields.every(f => f[2].length > 3));
assert.ok(!/<input[^>]*type="password"[^>]*data-keyboard/.test(html) && !read('tv/keyboard.js').includes('password'), 'não há modo de senha');
// Avisos de que a Central exige mouse e teclado.
assert.ok(/id="openPcHub"[^>]*aria-describedby="openPcHubNote"/.test(html) && /id="openPcHubNote"[^>]*>[^<]*mouse e teclado/.test(html));
assert.ok(/id="advCentral"[^>]*aria-describedby="advCentralNote"/.test(html) && /id="advCentralNote"[^>]*>[^<]*mouse e teclado/.test(html));
assert.ok(read('tv/advanced.js').includes('Ela exige mouse e teclado') && app.includes('Ela exige mouse e teclado'));
// As telas internas novas nunca usam o seletor do Windows, select nativo nem confirm() do navegador.
for (const file of ['tv/ui-stack.js', 'tv/ui-controls.js', 'tv/keyboard.js', 'tv/file-browser.js', ...centralFiles.map(name => 'tv/' + name + '.js')]) {
  const text = read(file);
  assert.ok(!text.includes('/api/hub/pick') && !/createElement\(['"]select['"]\)/.test(text) && !/[^.\w]confirm\(/.test(text.replace(/confirmDialog|Ui\.confirm|\.confirm\b/g, '')), file + ' não usa pick, select nem confirm()');
  assert.ok(!/createElement\(['"]input['"]\)|createElement\(['"]textarea['"]\)/.test(text), file + ': o campo é desenhado, sem <input> em foco');
}
// Códigos do controle: iguais no C# e no JavaScript.
const csharp = read('src/StreemuPlay.Core/NativeNavigation.cs');
const codes = Object.fromEntries([...csharp.matchAll(/(\w+Key) = (\d+)/g)].map(m => [m[1], Number(m[2])]));
assert.deepEqual(codes, { VolumeKey: 1001, Action1Key: 1002, ShoulderLeftKey: 1003, ShoulderRightKey: 1004, TriggerLeftKey: 1005, TriggerRightKey: 1006, MenuKey: 1007 });
const keyboard = read('tv/keyboard.js');
for (const code of [1001, 1002, 1003, 1004, 1005, 1006, 1007]) assert.ok(keyboard.includes('k === ' + code), 'o teclado trata o botão ' + code);

// ---- Símbolos do controle no rodapé: três controles, com e sem troca de confirmar/voltar ------------------------------------
const part = app.slice(app.indexOf('var PAD_FACES'), app.indexOf('function deviceLabel'));
function node(kind) { return { kind, html: '', text: '', classes: new Set(), label: '', getAttribute: n => (n === 'data-pad' ? kind : null), setAttribute(n, v) { if (n === 'aria-label') this.label = v; }, classList: { add: (...c) => c.forEach(x => node.last.classes.add(x)) }, set innerHTML(v) { this.html = v; }, get innerHTML() { return this.html }, set textContent(v) { this.text = v; }, get textContent() { return this.text } }; }
function render(controller, force) {
  const nodes = ['confirm', 'back', 'top', 'action1', 'l1', 'r1', 'l2', 'r2', 'menu', 'dpad'].map(k => { const n = node(k); n.classList = { add: (...c) => c.forEach(x => n.classes.add(x)) }; return n; });
  const ctx = { desktop: true, document: { querySelectorAll: () => nodes }, Array, Math };
  vm.createContext(ctx); vm.runInContext(part, ctx); ctx.renderPadGlyphs(controller, force);
  return Object.fromEntries(nodes.map(n => [n.kind, n.label]));
}
assert.deepEqual(render({ adapterId: 'dualsense', swapConfirmBack: false }), { confirm: '✕', back: '○', top: '△', action1: '□', l1: 'L1', r1: 'R1', l2: 'L2', r2: 'R2', menu: 'Options', dpad: 'Direcional' });
assert.deepEqual(render({ adapterId: 'dualsense', swapConfirmBack: true }), { confirm: '○', back: '✕', top: '△', action1: '□', l1: 'L1', r1: 'R1', l2: 'L2', r2: 'R2', menu: 'Options', dpad: 'Direcional' }, 'com a troca, o rodapé mostra confirmar e voltar invertidos');
assert.deepEqual(render({ adapterId: 'xinput', swapConfirmBack: false }), { confirm: 'A', back: 'B', top: 'Y', action1: 'X', l1: 'LB', r1: 'RB', l2: 'LT', r2: 'RT', menu: 'Menu', dpad: 'Direcional' });
assert.deepEqual(render({ adapterId: 'xinput', swapConfirmBack: true }), { confirm: 'B', back: 'A', top: 'Y', action1: 'X', l1: 'LB', r1: 'RB', l2: 'LT', r2: 'RT', menu: 'Menu', dpad: 'Direcional' });
assert.deepEqual(render({ adapterId: 'switch-pro', swapConfirmBack: false }), { confirm: 'B', back: 'A', top: 'X', action1: 'Y', l1: 'L', r1: 'R', l2: 'ZL', r2: 'ZR', menu: '+', dpad: 'Direcional' }, 'Switch Pro usa os nomes da Nintendo');
assert.deepEqual(render(null), { confirm: '✕', back: '○', top: '△', action1: '□', l1: 'L1', r1: 'R1', l2: 'L2', r2: 'R2', menu: 'Options', dpad: 'Direcional' }, 'sem controle conhecido, o padrão é o DualSense');
// Todo símbolo usado nos componentes é conhecido por renderPadGlyphs.
const used = new Set([...read('tv/keyboard.js').matchAll(/pad: '(\w+)'/g), ...read('tv/ui-controls.js').matchAll(/pad: '(\w+)'/g), ...read('tv/file-browser.js').matchAll(/pad: '(\w+)'/g),
  ...centralFiles.flatMap(name => [...read('tv/' + name + '.js').matchAll(/pad: '(\w+)'/g)])].map(m => m[1]));
assert.deepEqual([...used].filter(k => !['confirm', 'back', 'top', 'action1', 'l1', 'r1', 'l2', 'r2', 'menu', 'dpad'].includes(k)), [], 'o rodapé só usa símbolos que o app sabe desenhar');

console.log('PASS: interface do controle só no PC (sem referência na TV), campos do teclado, avisos da Central, códigos 1001-1007 iguais no C# e no JS e símbolos dos três controles.');
