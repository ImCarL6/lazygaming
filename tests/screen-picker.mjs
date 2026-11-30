import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';
import { loadUi } from './helpers/fake-dom.mjs';

// Botão Tela do topo do launcher e seletor de tela do jogo (mover o jogo em execução para outro monitor).
// O host responde GET /api/displays/game e POST /api/games/{id}/move-to-display; aqui o "PC" é um objeto combinado, sem rede.
const UP = 38, DOWN = 40, LEFT = 37, RIGHT = 39, OK = 13, BACK = 10009, ACTION1 = 1002;
const { ctx, ui, document, key, flush } = loadUi(['tv/ui-stack.js', 'tv/ui-controls.js', 'tv/central.js']);
const C = ctx.SPCentral;
const settle = async () => { for (let i = 0; i < 12; i++) await flush(); };

function pc(running = 'g1') {
  const state = { calls: [], running, hold: null, fail: null,
    displays: [{ id: 'D1', label: 'Monitor 1', primary: true, tv: false, current: true }, { id: 'D2', label: 'TV Samsung', primary: false, tv: true, current: false }] };
  state.call = (path, payload, limit) => {
    state.calls.push({ path, payload, limit, method: payload === undefined ? 'GET' : 'POST' });
    const answer = () => {
      if (path === '/api/displays/game') return JSON.parse(JSON.stringify({ displays: state.displays, running: state.running }));
      const move = /^\/api\/games\/([^/]+)\/move-to-display$/.exec(path);
      if (move) {
        if (state.fail) throw state.fail;
        state.displays = state.displays.map(d => ({ ...d, current: d.id === payload.display }));
        return { ok: true };
      }
      throw Error('rota inesperada ' + path);
    };
    return new Promise((resolve, reject) => { const run = () => { try { resolve(answer()); } catch (e) { reject(e); } }; if (state.hold && payload !== undefined) state.hold.push(run); else run(); });
  };
  return state;
}
const label = n => { const l = n && n.querySelector && n.querySelector('.ui-option-label'); return l ? l.textContent : null; };
const root = () => document.body.querySelector('.ct-displays');
const options = () => (root() ? [...root().querySelectorAll('.ui-option')] : []);
const stateNode = () => root().querySelector('.ct-state');
const origin = document.createElement('button'); document.body.appendChild(origin);

// ---- Seletor: lê as telas, marca a atual, move uma vez, mostra "Movendo…" e o resultado ----------------------------------------------
let host = pc(); C.configure({ api: host.call, brand: 'Streemu Play' });
origin.focus();
let result = null; const opened = C.chooseDisplay({ origin }).then(moved => { result = moved; });
await settle();
assert.equal(JSON.stringify(host.calls[0]), JSON.stringify({ path: '/api/displays/game', limit: 15000, method: 'GET' }), 'lê as telas com prazo próprio');
assert.equal(ui.depth(), 1, 'o seletor é uma camada da pilha');
assert.equal(options().map(label).join('|'), 'Monitor 1|TV Samsung');
assert.equal(options()[0].classList.contains('checked'), true, 'a tela atual vem marcada'); assert.equal(options()[1].classList.contains('checked'), false);
assert.equal(document.activeElement, options()[0], 'o foco começa na tela atual');
const badges = n => [...n.querySelectorAll('.ct-badge')].map(b => b.textContent);
assert.equal(badges(options()[0]).join('|'), 'Jogo aqui|Principal'); assert.equal(badges(options()[1]).join('|'), 'TV');

// Foco exclusivo: direções, quadrado e outros botões não escapam do seletor
for (const code of [LEFT, RIGHT, ACTION1, 1003, 1007]) key(code);
await settle(); assert.equal(ui.depth(), 1); assert.ok(document.activeElement.closest('.ct-displays'), 'o foco continua dentro do seletor');

// Escolher a tela atual não chama o PC
key(OK); await settle(); assert.equal(host.calls.filter(c => c.method === 'POST').length, 0, 'a tela atual não move nada');
assert.ok(stateNode().textContent.includes('já está nesta tela'));

// Mover: "Movendo…" enquanto espera, um POST só, com prazo de 30 s
key(DOWN); await settle(); assert.equal(label(document.activeElement), 'TV Samsung');
host.hold = []; key(OK); key(OK, { repeat: true }); key(OK); await settle();
assert.equal(stateNode().textContent, 'Movendo…', 'mostra o andamento');
assert.equal(JSON.stringify(host.calls.filter(c => c.method === 'POST').map(c => [c.path, c.payload, c.limit])), JSON.stringify([['/api/games/g1/move-to-display', { display: 'D2' }, 30000]]), 'uma chamada só, mesmo apertando de novo');
key(BACK); await settle(); assert.equal(ui.depth(), 1, 'voltar espera o movimento terminar');
host.hold.shift()(); host.hold = null; await settle();
assert.equal(stateNode().textContent, 'Jogo movido para TV Samsung.', 'avisa o sucesso');
assert.equal(stateNode().classList.contains('error'), false);
assert.equal(options().map(o => o.classList.contains('checked')).join(), 'false,true', 'a marca passa para a tela nova');
assert.equal(label(document.activeElement), 'TV Samsung'); assert.equal(ui.depth(), 1, 'o seletor fica aberto para a pessoa ver o resultado');

// Erro do host (400/409 com texto em português): aparece como veio e a marca não muda
host.fail = Object.assign(Error('Esse monitor está desligado no Windows.'), { status: 409 });
key(UP); await settle(); key(OK); await settle();
assert.equal(stateNode().textContent, 'Esse monitor está desligado no Windows.'); assert.equal(stateNode().classList.contains('error'), true);
assert.equal(options().map(o => o.classList.contains('checked')).join(), 'false,true', 'falhou: a tela atual continua a mesma');
host.fail = null;

// Voltar fecha, devolve o foco ao botão e avisa que algo foi movido
key(BACK); await settle(); await opened;
assert.equal(ui.depth(), 0); assert.equal(result, true, 'devolve true quando moveu');
assert.equal(document.activeElement, origin, 'o foco volta ao botão Tela');

// Sem jogo aberto: nada para escolher
host = pc(null); C.configure({ api: host.call }); result = null;
const none = C.chooseDisplay({ origin }).then(moved => { result = moved; }); await settle();
assert.equal(options().length, 0); assert.ok(stateNode().textContent.includes('Nenhum jogo'), 'explica por que está vazio');
key(OK); await settle(); assert.equal(host.calls.filter(c => c.method === 'POST').length, 0);
key(BACK); await settle(); await none; assert.equal(result, false); assert.equal(document.activeElement, origin);

// Falha ao ler as telas: o erro aparece e voltar fecha
host = pc(); host.call = () => Promise.reject(Object.assign(Error('O PC não respondeu.'), { retryable: true })); C.configure({ api: host.call });
const broken = C.chooseDisplay({ origin }); await settle();
assert.equal(stateNode().textContent, 'O PC não respondeu.'); key(BACK); await settle(); await broken; assert.equal(ui.depth(), 0);
assert.equal(C.limitFor('/api/displays/game'), 15000); assert.equal(C.limitFor('/api/games/x/move-to-display'), 30000);

// ---- Botão Tela no app.js: aparece só com jogo em execução e o Quadrado o aciona --------------------------------------------------------------
const app = readFileSync('tv/app.js', 'utf8');
const part = app.slice(app.indexOf('function updateScreenButton'), app.indexOf("if ($('screenButton')) $('screenButton').onclick"));
assert.ok(part.includes('function openScreenPicker') && part.includes('function handleScreenKey'));
function el(hidden = false) { return { hidden }; }
function appContext(extra = {}) {
  const els = { screenButton: el(true), options: el(true), advanced: el(true), gameOptions: el(true), setup: el(true), modal: el(true), transport: el(true), streemuDialog: el(true), firstRun: el(true) };
  const calls = [], sounds = [];
  const c = { desktop: true, $: id => els[id], volumeOpen: () => false, playMenuSound: n => sounds.push(n), run: action => { calls.push(action); return Promise.resolve(); }, els, calls, sounds, ...extra };
  vm.createContext(c); vm.runInContext(part, c); return c;
}
let app1 = appContext();
app1.updateScreenButton(undefined); assert.equal(app1.els.screenButton.hidden, true, 'sem jogo em execução o botão fica escondido');
app1.updateScreenButton({ id: 'g1', running: true }); assert.equal(app1.els.screenButton.hidden, false, 'com jogo em execução o botão aparece');
app1.updateScreenButton(undefined); assert.equal(app1.els.screenButton.hidden, true, 'e some quando o jogo fecha');
const tv = appContext({ desktop: false }); tv.updateScreenButton({ id: 'g1' }); assert.equal(tv.els.screenButton.hidden, true, 'na TV o botão nunca aparece');
// Quadrado (1002)
const press = (c, code, extra = {}) => c.handleScreenKey({ keyCode: code, preventDefault() { }, ...extra });
app1.updateScreenButton({ id: 'g1' });
assert.equal(press(app1, ACTION1), true); assert.equal(app1.calls.length, 1, 'o Quadrado abre a escolha de tela'); assert.equal(app1.sounds.join(), 'confirm');
assert.equal(press(app1, ACTION1, { repeat: true }), true); assert.equal(app1.calls.length, 1, 'segurar o botão não abre de novo');
assert.equal(press(app1, OK), false, 'outros botões passam');
app1.els.options.hidden = false; assert.equal(press(app1, ACTION1), false, 'com um painel aberto o Quadrado não é do botão Tela'); app1.els.options.hidden = true;
app1.volumeOpen = () => true; assert.equal(press(app1, ACTION1), false, 'nem com o volume aberto'); app1.volumeOpen = () => false;
app1.els.screenButton.hidden = true; assert.equal(press(app1, ACTION1), false, 'nem com o botão escondido');
// A ação: espera a interface do PC, abre o seletor pelo botão, atualiza o estado se moveu e devolve o foco
const log = [];
const app2 = appContext({ loadPcUi: async () => true, SPBrand: { name: 'Streemu Play' }, refresh: async () => log.push('refresh'), focusControl: n => log.push(['focus', n]),
  SPCentral: { chooseDisplay: async o => { log.push(['choose', o.origin]); return true; } } });
app2.updateScreenButton({ id: 'g1' }); app2.openScreenPicker(app2.els.screenButton); await app2.calls[0]();
assert.equal(log.length, 3); assert.ok(log[0][0] === 'choose' && log[0][1] === app2.els.screenButton && log[1] === 'refresh' && log[2][0] === 'focus' && log[2][1] === app2.els.screenButton, 'abre pelo botão, atualiza e devolve o foco');
const app3 = appContext({ loadPcUi: async () => false, SPBrand: { name: 'Streemu Play' } });
app3.openScreenPicker(app3.els.screenButton); await assert.rejects(app3.calls[0](), /Reinicie o Streemu Play/, 'se a interface do PC não carregou, avisa o que fazer');

console.log('PASS: botão Tela (só com jogo em execução, Quadrado) e seletor de tela do jogo (atual marcada, Movendo…, sucesso, erro, foco exclusivo e retorno ao botão).');
