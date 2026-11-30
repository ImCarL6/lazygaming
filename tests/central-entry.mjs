// Fase 5 do plano do controle: a Central interna (dentro do launcher) é a entrada padrão. Atalho, protocolo (--open-hub) e bandeja abrem a
// interna; a Central no navegador fica como recuperação (--open-hub-web, item da bandeja, Sistema) e como saída quando o WebView2 falta
// ou a abertura por dentro falha. A TV não vê nada disso.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const read = path => readFileSync(path, 'utf8');
const program = read('src/StreemuPlay.Host/Program.cs'), tray = read('src/StreemuPlay.Host/PcTray.cs'), launcher = read('scripts/Iniciador-PC.cs');
const commands = read('src/StreemuPlay.Host/LocalCommands.cs'), app = read('tv/app.js'), html = read('tv/index.html');

// Linha de comando: --open-hub vai para a interna; --open-hub-web para o navegador; o launcher sem WebView2 cai no navegador.
assert.ok(/args\.Contains\("--open-hub-web"\)/.test(program) && /openHubWeb \? "--hub-web" : openCentral \? "--hub" : "--launcher"/.test(program), 'CLI: --open-hub-web e --open-hub escolhem destinos diferentes');
assert.ok(/--hub-web"\)\) app\.Lifetime\.ApplicationStarted\.Register\(OpenHub\)/.test(program), 'ao iniciar com --hub-web abre a Central web');
assert.ok(/--hub"\)/.test(program) && /OpenCentralOrWeb\("library"\)/.test(program), 'ao iniciar com --hub abre a interna com saída para a web');
assert.ok(/MapPost\("\/api\/launcher\/central", async Task<IResult>/.test(program), 'rota nova assíncrona declara Task<IResult>');
assert.ok(/MapGet\("\/api\/launcher\/command"/.test(program), 'a página busca o pedido do host');
assert.ok(/\/api\/launcher\/central/.test(commands), 'o comando local da CLI é aceito pela chave do pc-command');
assert.ok(/"--open-hub-web"/.test(launcher) && /Array\.IndexOf\(args,"--hub"\)>=0\?"--open-hub"/.test(launcher), 'sem WebView2 o iniciador pede a Central web; com --hub pede a interna');
assert.ok(!/OpenHub\(\);?\s*\n?\s*\}\s*\n?\s*Task.*hub\b/.test(tray), 'sanidade: bandeja sem laço estranho');

// Bandeja: o item principal e o duplo clique abrem a interna; o item de recuperação abre a web.
assert.ok(/CentralItem = "Central de configurações"/.test(tray) && /RecoveryItem = "Central no navegador \(recuperação\)"/.test(tray), 'itens da bandeja existem');
assert.ok(/menu\.Items\.Add\(CentralItem,null,async \(_,_\) => await Execute\(central\)\)/.test(tray), 'o item principal abre a Central interna');
assert.ok(/menu\.Items\.Add\(RecoveryItem,null,\(_,_\) => hub\(\)\)/.test(tray), 'o item de recuperação abre a Central web');
assert.ok(/icon\.DoubleClick \+= async \(_,_\) => await Execute\(central\)/.test(tray), 'o duplo clique abre a interna');
assert.ok(/OpenCentralOrWeb\("settings"\)/.test(program), 'a bandeja liga a interna com saída para a web');

// A página: consumeLauncherCommand abre a interna e cai na web (recuperação) se falhar; TV e primeiro uso não são interrompidos.
const start = app.indexOf('async function consumeLauncherCommand()');
assert.ok(start > 0);
const source = app.slice(start, app.indexOf('\nif ($(\'openLibrary\')', start));
function build({ desktop = true, firstRun = false, command = { central: 'settings' }, openFails = false, commandFails = false, launchFails = false }) {
  const calls = [], opened = [], messages = [], reports = [];
  const context = { desktop, panelOpen: id => firstRun && id === 'firstRun',
    api: async (path, body) => { calls.push(path); if (path === '/api/launcher/command') { if (commandFails) throw Error('x'); return command; } if (path === '/api/hub/launch') { if (launchFails) throw Error('Sem navegador.'); return {}; } return {}; },
    openCentral: async tab => { opened.push(tab); if (openFails) throw Error('Falhou por dentro.'); }, message: text => messages.push(text),
    SPDiagnostics: { report: (kind) => reports.push(kind) }, console };
  vm.createContext(context); vm.runInContext(source, context);
  return { run: () => context.consumeLauncherCommand(), calls, opened, messages, reports };
}
let t = build({}); await t.run();
assert.deepEqual(t.opened, ['settings'], 'o pedido do host abre a Central interna na aba pedida'); assert.ok(!t.calls.includes('/api/hub/launch'), 'sem abrir o navegador');
t = build({ command: { central: null } }); await t.run(); assert.deepEqual(t.opened, [], 'sem pedido pendente, nada abre');
t = build({ desktop: false }); await t.run(); assert.deepEqual(t.calls, [], 'a TV nem consulta o pedido');
t = build({ firstRun: true }); await t.run(); assert.deepEqual(t.calls, [], 'o guia de primeiro uso não é atropelado (o pedido segue pendente)');
t = build({ commandFails: true }); await t.run(); assert.deepEqual(t.opened, [], 'host antigo ou sem resposta: nada quebra');
t = build({ openFails: true }); await t.run();
assert.ok(t.calls.includes('/api/hub/launch'), 'se a interna não abre, cai na Central no navegador'); assert.ok(/recuperação/.test(t.messages.join(' ')) && /mouse e teclado/.test(t.messages.join(' ')), 'e avisa que ela exige mouse e teclado'); assert.deepEqual(t.reports, ['central-open-failed']);
t = build({ openFails: true, launchFails: true }); await t.run(); assert.ok(/Falhou por dentro/.test(t.messages.join(' ')), 'se nem o navegador abre, mostra o erro');

// A mensagem do host aciona a consulta; o botão do app abre a interna e o navegador fica só em Sistema/Avançado.
assert.ok(/type === 'launcher-command'\) \{ if \(launcherReady\) consumeLauncherCommand\(\); return; \}/.test(app), 'a mensagem launcher-command consulta o pedido só depois do initialize');
assert.ok(/await run\([\s\S]{0,400}?launcherReady = true;[\s\S]{0,200}?await consumeLauncherCommand\(\);/.test(app), 'ao iniciar a página libera a mensagem depois do refresh e consulta o pedido (host ainda carregando o app)');
assert.ok(/var launcherReady = false;\s*async function initialize\(\)/.test(app), 'launcherReady começa falso, antes do initialize');
assert.ok(/\$\('openLibrary'\)\.onclick = function \(\) \{ var from = this; run\(function \(\) \{ return openCentral\('library', from\); \}\); \}/.test(app) && /\$\('openAddGame'\)\.onclick/.test(app), 'os botões da biblioteca abrem a interna');
assert.ok(!/Central exige mouse e teclado/.test(html) && !/Central exige mouse e teclado/.test(read('tv/advanced.js')), 'não resta o aviso antigo no botão principal');
assert.ok(/id="advCentral"[^>]*>Central no navegador \(recuperação\)/.test(html), 'a web fica como recuperação em Avançado');
assert.ok(/Central no navegador \(recuperação\)/.test(read('tv/central-system.js')) && /\/api\/hub\/launch/.test(read('tv/central-system.js')), 'e em Sistema');

// A TV não ganha arquivos novos: o pacote da TV não lista a Central interna.
const pack = read('scripts/Empacotar-TV.ps1');
assert.ok(!/central[\w-]*\.js/.test(pack), 'a TV não empacota nenhum arquivo da Central interna');
console.log('PASS: atalho, protocolo e bandeja abrem a Central interna com saída para a web; item de recuperação existe; a TV não vê nada disso.');
