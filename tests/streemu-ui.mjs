import assert from 'node:assert/strict';
import vm from 'node:vm';
import {readFileSync} from 'node:fs';

// Executa o bloco real "Streemu (P5)" do tv/app.js (TV e janela do PC usam o mesmo código) contra um DOM de mentira.
const source = readFileSync('tv/app.js', 'utf8');
const code = source.slice(source.indexOf('// ==== Streemu (P5) ===='), source.indexOf('// ==== fim Streemu ===='));
assert.ok(code.length > 500, 'bloco Streemu encontrado');
const html = readFileSync('tv/index.html', 'utf8');
for (const id of ['streemuCast','streemuCastLabel','streemuBadge','streemuDialog','streemuNote','streemuGroups','streemuResolutionGroup','streemuResolution','streemuFps','streemuSom','streemuPrivacy','streemuConfirm','streemuBack'])
  assert.ok(html.includes('id="' + id + '"'), 'index.html tem #' + id);
const flush = () => new Promise(resolve => setImmediate(resolve));

function fixture({games = [{id:'g',running:true}], state = null, store = {}} = {}) {
  const elements = {};
  const make = (id, extra = {}) => elements[id] = Object.assign({id, hidden: true, disabled: false, isConnected: true, dataset: {}, children: [], textContent: '', attrs: {},
    setAttribute(k, v) { this.attrs[k] = v; }, appendChild(c) { this.children.push(c); }}, extra);
  for (const id of ['streemuCast','streemuBadge','streemuDialog','streemuGroups','streemuResolutionGroup']) make(id);
  for (const id of ['streemuCastLabel','streemuNote','streemuConfirm','streemuBack','heroPlay']) make(id, {hidden: false});
  for (const id of ['streemuResolution','streemuFps','streemuSom','streemuPrivacy']) { make(id, {hidden: false}); Object.defineProperty(elements[id], 'innerHTML', {set() { this.children = []; }, get() { return ''; }}); }
  const calls = [], messages = [], asks = [];
  const handlers = {};
  const ctx = {libraryGames: games, controllerFocus: null, document: {activeElement: null, createElement() { return {attrs: {}, setAttribute(k, v) { this.attrs[k] = v; }}; }},
    localStorage: {getItem: k => store[k] ?? null, setItem: (k, v) => { store[k] = v; }},
    $: id => elements[id], focusControl(el) { ctx.controllerFocus = el; }, message: text => messages.push(text),
    ask: async (...args) => { asks.push(args); return ctx.askAnswer; }, askAnswer: true,
    setTimeout: fn => { setImmediate(fn); return 0; }, Promise, Array, String, Error,
    api: async (path, payload) => { calls.push({path, payload}); const h = handlers[path]; if (!h) throw Error('sem resposta para ' + path); return typeof h === 'function' ? h(payload) : h; }};
  vm.createContext(ctx); vm.runInContext(code, ctx);
  ctx.streemuState = state;
  return {ctx, elements, calls, messages, asks, handlers};
}
const ready = (extra = {}) => Object.assign({disponivel: true, pareado: true, conectado: true, instalado: true, aberto: true, abrindo: false, live: 'nenhuma', jogo: true}, extra);
const caps = {ok: true, capacidades: {fps: [30, 60], som: ['pc', 'so-app', 'sem-som'], privacidade: ['aberta'], ultimoFps: 60, ultimoSom: 'so-app'}};

// Estados da dock (função pura).
let f = fixture();
const view = (s, running = true) => JSON.parse(JSON.stringify(f.ctx.streemuView(s, running)));
assert.deepEqual(view(null), {cast: null, badge: false}, 'sem resposta do host: nada aparece');
assert.deepEqual(view({disponivel: false}), {cast: null, badge: false}, 'teste automático/sem ponte: nada aparece');
assert.deepEqual(view(ready({pareado: false})), {cast: null, badge: false}, 'sem pareamento não há Transmitir');
assert.equal(view(ready()).cast.text, 'Transmitir'); assert.equal(view(ready()).badge, false, 'pareado sem live: botão e sem selo');
assert.equal(view(ready(), false).cast, null, 'sem jogo aberto não há Transmitir');
assert.equal(view(ready({jogo: false})).cast.text, 'Transmitir a tela', 'jogo sem processo identificado transmite a tela inteira');
assert.deepEqual(view(ready({live: 'launcher'})), {cast: {action: 'stop', text: 'Encerrar live'}, badge: true}, 'live do launcher: Encerrar live e selo');
assert.deepEqual(view(ready({live: 'streemu'})), {cast: null, badge: true}, 'live do Streemu: só o selo');
assert.equal(view(ready({live: 'launcher'}), false).cast.text, 'Encerrar live', 'Encerrar live não depende do jogo estar aberto');

// Render nos elementos.
f = fixture({state: ready()}); f.ctx.renderStreemu();
assert.equal(f.elements.streemuCast.hidden, false); assert.equal(f.elements.streemuCastLabel.textContent, 'Transmitir'); assert.equal(f.elements.streemuBadge.hidden, true);
f.ctx.streemuState = ready({live: 'launcher'}); f.ctx.renderStreemu();
assert.equal(f.elements.streemuCastLabel.textContent, 'Encerrar live'); assert.equal(f.elements.streemuCast.dataset.action, 'stop'); assert.equal(f.elements.streemuBadge.hidden, false);
f.ctx.streemuState = ready({live: 'streemu'}); f.ctx.renderStreemu();
assert.equal(f.elements.streemuCast.hidden, true); assert.equal(f.elements.streemuBadge.hidden, false);

// Atualização do estado: erro do host (versão antiga) esconde tudo.
f = fixture(); f.handlers['/api/streemu'] = ready(); await f.ctx.streemuRefresh(); assert.equal(f.elements.streemuCast.hidden, false);
delete f.handlers['/api/streemu']; await f.ctx.streemuRefresh(); assert.equal(f.elements.streemuCast.hidden, true, 'falha ao consultar esconde a seção');

// Transmitir com o Streemu já conectado: capacidades da ponte, últimas escolhas marcadas, Confirmar manda só fps, som e privacidade (nunca pid).
f = fixture({state: ready(), store: {}});
f.handlers['/api/streemu/capacidades'] = caps; f.handlers['/api/streemu/transmitir'] = {ok: true}; f.handlers['/api/streemu'] = ready({live: 'launcher'});
let done = f.ctx.streemuDialog(); assert.equal(f.elements.streemuDialog.hidden, false); assert.equal(f.elements.streemuConfirm.disabled, true, 'Confirmar só depois das capacidades');
assert.equal(f.ctx.controllerFocus.id, 'streemuBack'); await done;
assert.equal(f.elements.streemuConfirm.disabled, false); assert.equal(f.ctx.controllerFocus.id, 'streemuConfirm');
const pressed = id => f.elements[id].children.filter(b => b.attrs['aria-pressed'] === 'true').map(b => b.textContent);
assert.deepEqual(f.elements.streemuFps.children.map(b => b.textContent), ['30 fps', '60 fps']);
assert.deepEqual(pressed('streemuFps'), ['60 fps'], 'último FPS marcado'); assert.deepEqual(pressed('streemuSom'), ['Só o jogo'], 'último som marcado');
assert.deepEqual(f.elements.streemuPrivacy.children.map(b => b.textContent), ['Aberta ao grupo'], 'só as opções que o Streemu oferece (hoje só aberta)');
assert.deepEqual(pressed('streemuPrivacy'), ['Aberta ao grupo']);
f.elements.streemuFps.children[0].onclick(); assert.deepEqual(pressed('streemuFps'), ['30 fps']);
f.elements.streemuConfirm.onclick(); await flush(); await flush();
const sent = f.calls.find(c => c.path === '/api/streemu/transmitir');
assert.deepEqual(JSON.parse(JSON.stringify(sent.payload)), {fps: 30, som: 'so-app', privacidade: 'aberta'}); assert.ok(!('processo' in sent.payload) && !('pid' in sent.payload), 'a interface não manda pid');
assert.equal(f.elements.streemuDialog.hidden, true, 'fecha ao iniciar'); assert.match(f.messages.at(-1), /Live iniciada/);
assert.equal(f.ctx.streemuState.live, 'launcher', 'estado atualizado depois de iniciar');

assert.equal(f.elements.streemuResolutionGroup.hidden, true, 'Streemu antigo: sem grupo de resolução');
// Resolução: opções e última escolha vêm do Streemu; Original (0) é uma escolha válida.
f = fixture({state: ready(), store: {}});
f.handlers['/api/streemu/capacidades'] = {ok: true, capacidades: {...caps.capacidades, alturas: [720, 1080, 1440, 0], ultimaAltura: 0}};
f.handlers['/api/streemu/transmitir'] = {ok: true}; f.handlers['/api/streemu'] = ready({live: 'launcher'});
await f.ctx.streemuDialog(); assert.equal(f.elements.streemuResolutionGroup.hidden, false);
assert.deepEqual(f.elements.streemuResolution.children.map(b => b.textContent), ['720p', '1080p', '1440p', 'Original']);
assert.deepEqual(f.elements.streemuResolution.children.filter(b => b.attrs['aria-pressed'] === 'true').map(b => b.textContent), ['Original']);
f.elements.streemuConfirm.onclick(); await flush(); await flush();
assert.equal(f.calls.find(c => c.path === '/api/streemu/transmitir').payload.altura, 0, 'Original vai no pedido');

// Privacidade vem de capacidades e a última escolha é lembrada se ainda existe.
f = fixture({state: ready(), store: {'streemu-privacidade': 'privada'}});
f.handlers['/api/streemu/capacidades'] = {ok: true, capacidades: {...caps.capacidades, privacidade: ['aberta', 'privada']}};
await f.ctx.streemuDialog(); assert.deepEqual(pressed('streemuPrivacy'), ['Privada']); assert.equal(f.elements.streemuPrivacy.children.length, 2);
f = fixture({state: ready(), store: {'streemu-privacidade': 'privada'}}); f.handlers['/api/streemu/capacidades'] = caps;
await f.ctx.streemuDialog(); assert.deepEqual(pressed('streemuPrivacy'), ['Aberta ao grupo'], 'privada não oferecida: não fica marcada');

// Voltar fecha, devolve o foco e ignora respostas tardias.
f = fixture({state: ready()}); const origin = {id: 'origem', isConnected: true}; f.ctx.controllerFocus = origin;
let later; f.handlers['/api/streemu/capacidades'] = () => new Promise(r => later = r);
done = f.ctx.streemuDialog(); await flush(); f.elements.streemuBack.onclick();
assert.equal(f.elements.streemuDialog.hidden, true); assert.equal(f.ctx.controllerFocus, origin); later(caps); await done;
assert.equal(f.elements.streemuDialog.hidden, true, 'resposta tardia não reabre'); assert.equal(f.elements.streemuConfirm.disabled, true);

// D3: Streemu fechado → "Abrindo o Streemu…" → conecta.
f = fixture({state: ready({conectado: false, aberto: false}), store: {}});
let polls = 0;
f.handlers['/api/streemu/preparar'] = ready({conectado: false, abrindo: true}); f.handlers['/api/streemu'] = () => ready({conectado: ++polls >= 2, abrindo: polls < 2});
f.handlers['/api/streemu/capacidades'] = caps;
done = f.ctx.streemuDialog(); assert.equal(f.elements.streemuNote.textContent, 'Abrindo o Streemu…'); await done;
assert.equal(f.elements.streemuConfirm.disabled, false, 'depois que o canal sobe, as opções aparecem');
assert.equal(f.calls[0].path, '/api/streemu/preparar');

// D3: não abriu em 30 s → "Abra o Streemu no PC".
f = fixture({state: ready({conectado: false})});
f.handlers['/api/streemu/preparar'] = ready({conectado: false, abrindo: true}); f.handlers['/api/streemu'] = ready({conectado: false, abrindo: false, erroAbrir: 'Abra o Streemu no PC e tente de novo.'});
await f.ctx.streemuDialog(); assert.equal(f.elements.streemuNote.textContent, 'Abra o Streemu no PC e tente de novo.'); assert.equal(f.elements.streemuConfirm.disabled, true); assert.equal(f.elements.streemuGroups.hidden, true);
assert.equal(f.elements.streemuDialog.hidden, false, 'Voltar continua disponível'); assert.equal(f.ctx.controllerFocus.id, 'streemuBack');

// Erros do Streemu aparecem com o texto da ponte (motivo e próxima ação), sem fechar a tela.
f = fixture({state: ready()}); f.handlers['/api/streemu/capacidades'] = caps;
f.handlers['/api/streemu/transmitir'] = {ok: false, codigo: 'sem-janela', error: 'O Streemu não achou a janela do jogo. Espere o jogo abrir e tente de novo.'};
await f.ctx.streemuDialog(); f.elements.streemuConfirm.onclick(); await flush(); await flush();
assert.match(f.elements.streemuNote.textContent, /não achou a janela do jogo/); assert.equal(f.elements.streemuDialog.hidden, false); assert.equal(f.elements.streemuConfirm.disabled, false, 'dá para tentar de novo');
f = fixture({state: ready()}); f.handlers['/api/streemu/capacidades'] = {ok: false, error: 'Esta versão do Streemu não oferece isso. Atualize o Streemu e tente de novo.'};
await f.ctx.streemuDialog(); assert.match(f.elements.streemuNote.textContent, /Atualize o Streemu/); assert.equal(f.elements.streemuConfirm.disabled, true);
f = fixture({state: ready()}); f.handlers['/api/streemu/capacidades'] = {ok: true, capacidades: {fps: [], som: [], privacidade: []}};
await f.ctx.streemuDialog(); assert.match(f.elements.streemuNote.textContent, /não ofereceu opções/); assert.equal(f.elements.streemuGroups.hidden, true);

// Encerrar live: confirma, chama o host e atualiza.
f = fixture({state: ready({live: 'launcher'})}); f.handlers['/api/streemu/encerrar'] = {ok: true}; f.handlers['/api/streemu'] = ready({live: 'nenhuma'});
await f.ctx.streemuStop(); assert.equal(f.asks.length, 1); assert.ok(f.calls.some(c => c.path === '/api/streemu/encerrar'));
assert.equal(f.messages.at(-1), 'Live encerrada.'); assert.equal(f.elements.streemuBadge.hidden, true);
f = fixture({state: ready({live: 'launcher'})}); f.ctx.askAnswer = false; await f.ctx.streemuStop(); assert.equal(f.calls.length, 0, 'cancelar não encerra');
f = fixture({state: ready({live: 'launcher'})}); f.handlers['/api/streemu/encerrar'] = {ok: false, error: 'A live no ar foi iniciada no Streemu. Encerre por lá.'}; f.handlers['/api/streemu'] = ready({live: 'launcher'});
await f.ctx.streemuStop(); assert.match(f.messages.at(-1), /Encerre por lá/);

console.log('PASS: Streemu na TV e na janela do PC (sem pareamento, pareado sem live, live do launcher, live do Streemu, Abrindo o Streemu, sem resposta, erros, capacidades, últimas escolhas).');
