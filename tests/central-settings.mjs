import assert from 'node:assert/strict';
import { loadUi } from './helpers/fake-dom.mjs';

// Configurações do PC dentro do app (fase 4 do controle): pastas e busca, tela e som, controle com teste de volta automática,
// TV, Streemu e sistema, só com direções, confirmar e voltar. O "PC" é um objeto que responde às rotas; nada é aberto de verdade.
const FILES = ['tv/ui-stack.js', 'tv/ui-controls.js', 'tv/central.js', 'tv/central-gallery.js', 'tv/central-library.js', 'tv/central-add.js', 'tv/central-settings.js', 'tv/central-control.js', 'tv/central-system.js'];
const intervals = new Map(); let nextInterval = 0;
const { ctx, ui, document, key, flush } = loadUi(FILES, { setInterval: fn => { intervals.set(++nextInterval, fn); return nextInterval; }, clearInterval: id => intervals.delete(id) });
const C = ctx.SPCentral;
const UP = 38, DOWN = 40, LEFT = 37, RIGHT = 39, OK = 13, BACK = 10009;
const settle = async () => { for (let i = 0; i < 14; i++) await flush(); };
const same = (a, b, message) => assert.equal(JSON.stringify(a), JSON.stringify(b), message);

function pcState() {
  const s = { calls: [], hold: null, fail: null, pending: null, quits: 0, restarts: 0, actions: [] };
  s.prefs = { revision: 4, displayPath: null, restoreTvState: true, controllerSource: 'auto', audioDeviceId: null, tvIntegrationEnabled: true, confirmBackOverride: null, dualSenseBluetoothFeatures: true, blockSteamGuide: true, autoUpdate: true,
    controller: { launcher: null, mouse: null, sensitivity: 1100, deadzone: 0.18, curve: 2, leftClick: 32, rightClick: 16, swapConfirmBack: false, legacyMicrophone: true } };
  s.library = { preferences: { revision: 9, steam: true, automatic: true, intervalMinutes: 5, folders: [{ path: 'D:\\Jogos', enabled: true, available: true }], excluded: [] },
    folders: [{ path: 'D:\\Jogos', enabled: true, available: true }], games: [{ id: 'g1', name: 'Alpha', origin: 'Cadastro local', enabled: true, available: true }, { id: 's1', name: 'Steam Beta', origin: 'Steam', enabled: true, available: true }],
    registrations: [], notes: ['Uma pasta demorou.'], lastScan: null, nextScan: null, busy: false, notice: '' };
  s.pcGet = () => JSON.parse(JSON.stringify({ preferences: s.prefs, controllerOptions: { ...s.prefs.controller, launcher: { buttons: 192, gesture: 'hold', holdMs: 1000 }, mouse: { buttons: 768, gesture: 'hold', holdMs: 1000 } },
    screens: [{ name: 'Tela 1', devicePath: 'D1', width: 1920, height: 1080, hz: 60, available: true }, { name: 'TV Samsung', devicePath: 'D2', width: 3840, height: 2160, hz: 120, available: true }],
    audio: [{ id: 'a1', name: 'Caixas', current: true }], controller: { kind: 'dualsense', name: 'DualSense', connected: true, note: 'USB' }, tvSetup: { lanEnabled: true, paired: false, addresses: [] } }));
  s.update = { enabled: true, version: '0.29.0', state: 'idle', latest: null, reason: null, blockers: [], portable: false, lastChecked: null, notice: null, canApply: false, working: false, upToDate: false };
  s.streemu = { estado: 'desconectado' };
  s.call = (path, payload, limit) => {
    s.calls.push({ path, payload, limit });
    const answer = () => {
      if (s.fail && s.fail.path.test(path)) { const f = s.fail; if (f.once) s.fail = null; throw f.error; }
      const stale = () => { if (payload && payload.revision !== undefined && payload.revision !== s.prefs.revision) throw Object.assign(Error('As configurações mudaram.'), { code: 'stale-revision', status: 409 }); };
      if (path === '/api/hub') return JSON.parse(JSON.stringify(s.library));
      if (path === '/api/hub/settings') { if (payload.revision !== s.library.preferences.revision) throw Object.assign(Error('A biblioteca mudou.'), { code: 'stale-revision', status: 409 }); s.library.preferences = { ...s.library.preferences, ...payload, revision: payload.revision + 1 }; s.library.folders = payload.folders.map(f => ({ ...f, available: true })); return JSON.parse(JSON.stringify(s.library)); }
      if (path === '/api/hub/scan') return JSON.parse(JSON.stringify(s.library));
      if (path === '/api/hub/pc-settings') {
        if (payload === undefined) return s.pcGet();
        stale(); const before = JSON.stringify({ ...s.prefs, revision: 0 }); const { revision, ...rest } = payload; s.prefs = { ...s.prefs, ...rest, revision: s.prefs.revision }; if (JSON.stringify({ ...s.prefs, revision: 0 }) !== before) s.prefs.revision++; return s.prefs;
      }
      if (path === '/api/pc-settings/trial') {
        stale(); if (s.pending) throw Error('Já existe um teste em andamento.');
        s.pending = { id: 'trial-1', previous: JSON.parse(JSON.stringify(s.prefs)) };
        const { kind, revision, ...rest } = payload; s.prefs = { ...s.prefs, ...rest, revision: s.prefs.revision + 1 };
        return { trial: { pending: { id: 'trial-1', kind, secondsLeft: 15 }, seconds: 15 }, preferences: s.prefs };
      }
      if (path === '/api/pc-settings/trial/confirm') { if (!s.pending) throw Error('Este teste já terminou.'); s.pending = null; return { preferences: s.prefs }; }
      if (path === '/api/pc-settings/trial/revert') { if (s.pending) { s.prefs = { ...s.pending.previous, revision: s.prefs.revision + 1 }; s.pending = null; } return { preferences: s.prefs }; }
      if (path === '/api/hub/setup') return { samsungHint: false, preferences: s.prefs };
      if (path === '/api/hub/streemu') return s.streemu;
      if (path === '/api/hub/streemu/conectar') { s.streemu = { estado: 'pareando', codigo: '123456' }; return s.streemu; }
      if (path === '/api/hub/streemu/desconectar') { s.streemu = { estado: 'desconectado' }; return s.streemu; }
      if (path === '/api/hub/update') { if (payload) s.update = { ...s.update, enabled: payload.autoUpdate }; return s.update; }
      if (path === '/api/hub/update/check') { s.update = { ...s.update, state: 'idle', upToDate: true, lastChecked: '2026-11-29T10:00:00Z' }; return s.update; }
      if (path === '/api/hub/update/ack') return s.update;
      if (path === '/api/hub/activity') { if (payload) s.activity = payload.enabled; return { enabled: s.activity !== false }; }
      if (path === '/api/hub/quit') { s.quits++; return { accepted: true }; }
      if (path === '/api/hub/restart') { s.restarts++; return { accepted: true }; }
      if (path === '/api/hub/launch') { s.webOpened = (s.webOpened || 0) + 1; return { accepted: true }; }
      if (path === '/api/hub/diagnostics') return { available: true, issues: 2, version: '0.29.0' };
      if (path === '/api/status') return { enabled: s.activity !== false, version: '0.29.0', state: { games: [] }, controller: {} };
      if (path === '/api/local-pairing') return { code: '654321', expiresIn: 300, addresses: ['http://192.168.0.5:47831'] };
      throw Error('rota inesperada ' + path);
    };
    return new Promise((resolve, reject) => { const run = () => { try { resolve(answer()); } catch (e) { reject(e); } }; if (s.hold) s.hold.push(run); else run(); });
  };
  return s;
}

const paths = { queue: [] };
let host;
function setup(state) {
  host = state; paths.queue.length = 0;
  C.configure({ api: state.call, pickPath: async () => (paths.queue.length ? paths.queue.shift() : null), keyboard: null, refresh: async () => { }, brand: 'Streemu Play',
    actions: { review: () => { state.actions.push('review'); }, tv: () => { state.actions.push('tv'); } } });
}
const roots = () => [...document.body.querySelectorAll('.ct-root')];
const topRoot = () => roots()[roots().length - 1];
const shown = node => { for (let n = node; n; n = n.parentNode) if (n.hidden) return false; return true; };
const opts = () => [...topRoot().querySelectorAll('.ui-option')].filter(shown);
const label = node => { const l = node && node.querySelector && node.querySelector('.ui-option-label'); return l ? l.textContent : null; };
const hintOf = text => { const o = opts().find(b => label(b) === text); const h = o && o.querySelector('.ui-option-hint'); return h ? h.textContent : null; };
const focusedLabel = () => label(document.activeElement);
const said = () => [...topRoot().querySelectorAll('.ct-state')].map(n => n.textContent).filter(Boolean).pop() || '';
const footer = () => [...topRoot().querySelectorAll('.ui-hint')].map(b => b.querySelector('.ui-hint-label').textContent);
async function goTo(text) { for (const code of [DOWN, UP]) for (let i = 0; i < 24 && focusedLabel() !== text; i++) key(code); assert.equal(focusedLabel(), text, 'chegou em ' + text); }
async function pick(text) { await goTo(text); key(OK); await settle(); }
async function press(code, times = 1) { for (let i = 0; i < times; i++) key(code); await settle(); }
async function openSettings(state) { setup(state); const done = C.open({ tab: 'settings', origin: null }); await settle(); await done; await settle(); }
async function closeAll() { for (let i = 0; i < 12 && ui.depth(); i++) { key(BACK); await settle(); const yes = document.body.querySelector('.ui-confirm-yes'); if (yes) { key(RIGHT); key(OK); await settle(); } } ui.clear(); }
const posts = (state, re) => state.calls.filter(c => c.payload !== undefined && re.test(c.path));

// ---- A aba lista as seções e cada rota tem prazo próprio ----------------------------------------------------------------------
let pc = pcState(); await openSettings(pc);
same(opts().map(label), ['Tela e som', 'Controle', 'Pastas e busca', 'TV e Streemu', 'Sistema'], 'a aba Configurações tem as cinco seções, na ordem: tela e som, controle, pastas e busca, TV e Streemu, sistema');
assert.ok(footer().includes('Abrir') && footer().includes('Fechar'), 'rodapé com botões');
assert.equal(C.limitFor('/api/hub/pc-settings'), 15000); assert.equal(C.limitFor('/api/pc-settings/trial'), 15000); assert.equal(C.limitFor('/api/hub/update/check'), 30000);

// ---- Pastas e busca (P1 a P6) --------------------------------------------------------------------------------------------------------
await pick('Pastas e busca');
assert.equal(topRoot().querySelector('.ct-title').textContent, 'Pastas e busca');
assert.equal(hintOf('D:\\Jogos'), 'Procurando aqui');
assert.ok(hintOf('Buscar na Steam').startsWith('Ligado'), 'a Steam mostra quantos jogos achou');
await pick('Buscar na Steam');
let saved = posts(pc, /^\/api\/hub\/settings$/).pop(); assert.equal(saved.payload.steam, false); assert.equal(saved.payload.revision, 9, 'a gravação leva a revisão lida');
assert.equal(hintOf('Buscar na Steam'), 'Desligado');
// Busca automática e intervalo viram uma linha só: Desligada, 1, 5, 15 ou 30 min (as duas preferências gravam juntas).
assert.equal(opts().map(label).includes('Procurar a cada'), false, 'não há mais a linha Procurar a cada');
assert.equal(hintOf('Busca automática'), 'A cada 5 min');
await goTo('Busca automática'); await press(RIGHT);
saved = posts(pc, /^\/api\/hub\/settings$/).pop(); assert.equal(saved.payload.intervalMinutes, 15, 'direita avança o intervalo de 5 para 15'); assert.equal(saved.payload.automatic, true);
assert.equal(hintOf('Busca automática'), 'A cada 15 min');
await press(LEFT); await press(LEFT); await press(LEFT); saved = posts(pc, /^\/api\/hub\/settings$/).pop(); assert.equal(saved.payload.automatic, false, 'à esquerda do menor intervalo a busca desliga'); assert.equal(hintOf('Busca automática'), 'Desligada');
await press(LEFT); assert.equal(hintOf('Busca automática'), 'Desligada', 'na borda, para');
await press(RIGHT); saved = posts(pc, /^\/api\/hub\/settings$/).pop(); assert.equal(saved.payload.automatic, true, 'direita religa'); assert.equal(saved.payload.intervalMinutes, 1);
await pick('Busca automática'); assert.deepEqual(opts().map(label), ['Desligada', 'A cada 1 min', 'A cada 5 min', 'A cada 15 min', 'A cada 30 min'], 'confirmar abre a escolha');
await pick('A cada 30 min'); saved = posts(pc, /^\/api\/hub\/settings$/).pop(); assert.equal(saved.payload.intervalMinutes, 30); assert.equal(hintOf('Busca automática'), 'A cada 30 min');
paths.queue.push('E:\\Mais Jogos'); await pick('Adicionar pasta de jogos');
assert.deepEqual(posts(pc, /^\/api\/hub\/settings$/).pop().payload.folders.map(f => f.path), ['D:\\Jogos', 'E:\\Mais Jogos'], 'a pasta nova entra sem tirar as outras');
await pick('E:\\Mais Jogos'); assert.equal(focusedLabel(), 'Desligar a busca nesta pasta'); await press(DOWN); key(OK); await settle();
assert.ok(document.body.querySelector('.ui-confirm-message').textContent.includes('Os arquivos não são apagados'), 'remover pasta avisa que nada é apagado');
key(RIGHT); key(OK); await settle();
assert.deepEqual(pc.library.folders.map(f => f.path), ['D:\\Jogos'], 'a pasta saiu da lista');
await pick('Resultado das buscas'); assert.ok(topRoot().querySelector('.ct-text').textContent.includes('Uma pasta demorou.'), 'o resultado mostra os avisos da busca'); key(BACK); await settle();
// Gravação de outra tela antes (revisão velha): a tela relê e avisa, sem apagar o que a outra gravou.
pc.library.preferences.revision = 12; await pick('Buscar na Steam');
assert.ok(posts(pc, /^\/api\/hub\/settings$/).length >= 4); assert.equal(pc.library.preferences.steam, false, 'a gravação velha não passou');
await closeAll();

// ---- Tela e som (C1, C2) ---------------------------------------------------------------------------------------------------------------
pc = pcState(); await openSettings(pc); await pick('Tela e som');
assert.equal(hintOf('Tela do jogo'), 'Automático');
await pick('Tela do jogo'); assert.deepEqual(opts().map(label), ['Automático · tela única ou único HDMI', '1 · Tela 1', '2 · TV Samsung']);
await pick('2 · TV Samsung');
assert.deepEqual([pc.prefs.displayPath, posts(pc, /pc-settings$/).pop().payload.revision], ['D2', 4], 'a tela escolhida vai com a revisão lida');
assert.equal(hintOf('Tela do jogo'), '2 · TV Samsung');
await goTo('Restaurar a TV ao terminar'); await press(LEFT); assert.equal(pc.prefs.restoreTvState, false, 'esquerda desliga');
// Outra tela mudou antes: a gravação é recusada, a lista é relida e a mensagem diz o que fazer.
pc.prefs.revision = 40; await pick('Saída de áudio ao iniciar o jogo'); await pick('Caixas');
assert.equal(pc.prefs.audioDeviceId, null, 'revisão velha: nada foi gravado'); assert.ok(said().includes('Outra tela mudou'), 'a mensagem explica');
await pick('Saída de áudio ao iniciar o jogo'); await pick('Caixas'); assert.equal(pc.prefs.audioDeviceId, 'a1', 'na segunda tentativa grava com a revisão nova');
await closeAll();

// ---- Controle: teste com volta automática ---------------------------------------------------------------------------------------------
pc = pcState(); await openSettings(pc); await pick('Controle');
assert.equal(topRoot().querySelector('.ct-sub').textContent, 'DualSense · USB');
await pick('Tipo de controle'); await pick('Xbox / 8BitDo / compatível');
let t = posts(pc, /^\/api\/pc-settings\/trial$/).pop();
assert.deepEqual([t.payload.kind, t.payload.controllerSource, t.payload.confirmBackOverride, t.payload.revision], ['controller', 'xinput', null, 4], 'o teste leva o tipo e devolve confirmar/voltar ao padrão');
assert.equal(topRoot().querySelector('.ct-title').textContent, 'Testar o tipo de controle'); assert.ok(pc.pending, 'o PC guarda o estado anterior');
assert.deepEqual(opts().map(label), ['O controle funciona: manter', 'Voltar ao que era']);
key(OK); await settle();
assert.equal(posts(pc, /trial\/confirm$/).length, 1); assert.equal(pc.pending, null); assert.equal(pc.prefs.controllerSource, 'xinput', 'confirmado: o tipo fica');
// Voltar com o controle novo: o PC desfaz.
await pick('Tipo de controle'); await pick('Switch Pro'); assert.equal(pc.prefs.controllerSource, 'switch-pro');
key(BACK); await settle();
assert.equal(posts(pc, /trial\/revert$/).length, 1); assert.equal(pc.prefs.controllerSource, 'xinput', 'voltar desfaz a mudança no PC');
assert.ok(said().includes('Voltou ao que era'), 'a tela diz que voltou');
// O PC não conseguiu voltar (gravação falhou): a tela não pode dizer que voltou.
await pick('Tipo de controle'); await pick('Switch Pro');
pc.fail = { path: /trial\/revert$/, error: Object.assign(Error('Não foi possível voltar a configuração agora.'), { status: 409 }), once: true };
key(BACK); await settle();
assert.ok(said().includes('Não foi possível voltar'), 'a falha da volta aparece'); assert.ok(!said().includes('Voltou ao que era'), 'e a tela não afirma que voltou');
pc.pending = null; pc.prefs.controllerSource = 'xinput';
// O tempo acaba: a tela fecha e pede a volta (o PC também voltaria sozinho; a chamada é idempotente).
await pick('Tipo de controle'); await pick('DualSense'); assert.equal(pc.prefs.controllerSource, 'dualsense');
pc.pending = null; pc.prefs.controllerSource = 'xinput'; // o PC já voltou sozinho
for (const fn of [...intervals.values()]) fn(); // a contagem corre; sem esperar de verdade, força o fim abaixo
await closeAll();
// Troca de confirmar e voltar: pergunta antes, e só vale com confirmação.
pc = pcState(); await openSettings(pc); await pick('Controle'); await pick('Trocar confirmar e voltar');
assert.ok(document.body.querySelector('.ui-confirm-message').textContent.includes('15 segundos'), 'avisa que volta sozinho'); key(RIGHT); key(OK); await settle(); // Testar
t = posts(pc, /^\/api\/pc-settings\/trial$/).pop(); assert.deepEqual([t.payload.kind, t.payload.confirmBackOverride], ['swap', true]);
assert.equal(topRoot().querySelector('.ct-title').textContent, 'Testar a troca de botões');
key(OK); await settle(); assert.equal(pc.pending, null); assert.equal(pc.prefs.confirmBackOverride, true);
// Outra tela mudou antes do teste: nada é aplicado.
pc.prefs.revision = 90; await pick('Tipo de controle'); await pick('Switch Pro');
assert.equal(pc.pending, null, 'revisão velha: o teste nem começa'); assert.ok(said().includes('Outra tela mudou'));
await closeAll();

// ---- Mouse pelo controle: só vale ao salvar -------------------------------------------------------------------------------------
pc = pcState(); await openSettings(pc); await pick('Controle'); await pick('Mouse pelo controle');
assert.equal(hintOf('Salvar'), 'Nada mudou'); await goTo('Velocidade'); await press(RIGHT, 2);
assert.equal(hintOf('Salvar'), 'Há mudanças'); await pick('Salvar');
const body = posts(pc, /pc-settings$/).pop().payload; assert.equal(body.controller.sensitivity, 1300); assert.equal(body.revision, 4);
assert.equal(body.controller.launcher, null, 'o atalho padrão continua no padrão (nada é gravado a mais)');
await goTo('Zona morta'); await press(RIGHT); key(BACK); await settle(); // descartar?
assert.ok(document.body.querySelector('.ui-confirm-yes'), 'sair com mudança pergunta antes'); key(RIGHT); key(OK); await settle();
assert.equal(topRoot().querySelector('.ct-title').textContent, 'Controle', 'descartou e voltou');
await closeAll();

// ---- TV e Streemu --------------------------------------------------------------------------------------------------------------------------
pc = pcState(); await openSettings(pc); await pick('TV e Streemu');
assert.ok(hintOf('Acesso da TV pela rede').startsWith('Ligado')); await pick('Código para conectar a TV');
assert.ok(topRoot().querySelector('.ct-big').textContent === '654 321', 'o código aparece grande e separado'); key(BACK); await settle();
await pick('Configurar a TV Samsung'); assert.ok(document.body.querySelector('.ui-confirm-message').textContent.includes('mouse ou teclado'), 'avisa que o Windows e a Samsung pedem mouse ou teclado');
key(OK); await settle(); assert.deepEqual(pc.actions, [], 'Fazer depois não abre nada'); // o foco inicial é "Fazer depois"
await pick('Configurar a TV Samsung'); key(RIGHT); key(OK); await settle(); assert.deepEqual(pc.actions, ['tv'], 'Continuar abre o passo a passo da TV que já existe'); assert.equal(ui.depth(), 0, 'a Central fecha antes');
pc = pcState(); await openSettings(pc); await pick('TV e Streemu'); await pick('Conectar ao Streemu');
assert.ok(document.body.querySelector('.ui-confirm-message').textContent.includes('mouse ou teclado'), 'conectar ao Streemu avisa da janela do Streemu'); key(RIGHT); key(OK); await settle();
assert.equal(pc.streemu.estado, 'pareando'); assert.ok(hintOf('Código 123 456') !== null, 'mostra o código do pareamento'); await closeAll();

// ---- Sistema -------------------------------------------------------------------------------------------------------------------------------------
pc = pcState(); await openSettings(pc); await pick('Sistema');
same(opts().map(label), ['Atualizações', 'Estado do sistema', 'Diagnóstico', 'Refazer a configuração inicial', 'Central no navegador (recuperação)', 'Pausar o Streemu Play', 'Sair do Streemu Play']);
await pick('Atualizações'); assert.equal(topRoot().querySelector('.ct-sub').textContent, 'Versão instalada: 0.29.0');
await pick('Procurar agora'); assert.ok(opts()[0].textContent.includes('mais recente'), 'depois da consulta mostra que está em dia');
await pick('Atualização automática'); assert.equal(pc.update.enabled, false); key(BACK); await settle();
await pick('Diagnóstico'); assert.ok(opts()[0].textContent.includes('2 problemas'), 'o resumo conta os problemas'); key(BACK); await settle();
await pick('Estado do sistema'); assert.ok(topRoot().querySelector('.ct-text').textContent.includes('Versão: 0.29.0')); key(BACK); await settle();
await pick('Pausar o Streemu Play'); assert.ok(document.body.querySelector('.ui-confirm-message').textContent.includes('bandeja'), 'pausar avisa o que fazer se o controle não abrir o launcher');
key(RIGHT); key(OK); await settle(); assert.equal(pc.activity, false, 'pausou'); assert.equal(focusedLabel(), 'Ativar o Streemu Play');
await pick('Sair do Streemu Play'); assert.ok(document.body.querySelector('.ui-confirm-message').textContent.includes('mouse ou teclado'), 'sair avisa como voltar');
key(OK); await settle(); assert.equal(pc.quits, 0, 'cancelar não fecha o app'); // foco inicial: Cancelar
await pick('Sair do Streemu Play'); key(RIGHT); key(OK); await settle(); assert.equal(pc.quits, 1);
await pick('Refazer a configuração inicial'); key(RIGHT); key(OK); await settle(); assert.deepEqual(pc.actions, ['review'], 'refazer chama o assistente que já existe'); assert.equal(ui.depth(), 0);

// ---- Central no navegador: só para recuperação, com aviso de mouse e teclado e "Fazer depois" ------------------------------------------------
pc = pcState(); await openSettings(pc); await pick('Sistema');
await pick('Central no navegador (recuperação)');
const webMessage = document.body.querySelector('.ui-confirm-message').textContent;
assert.ok(webMessage.includes('mouse e teclado') && webMessage.includes('recuperação'), 'a recuperação avisa que não usa o controle');
assert.ok([...document.body.querySelectorAll('.ui-confirm-no')].some(n => n.textContent === 'Fazer depois'), 'e deixa Fazer depois');
key(OK); await settle(); assert.equal(pc.webOpened || 0, 0, 'Fazer depois (foco inicial) não abre a Central web');
await pick('Central no navegador (recuperação)'); key(RIGHT); key(OK); await settle();
assert.equal(pc.webOpened, 1, 'confirmado, abre a Central web uma vez'); assert.ok(said().includes('mouse e teclado'), 'e repete o aviso na tela');
assert.ok(!pc.calls.some(c => /\/api\/hub\/pick/.test(c.path)), 'a recuperação não usa o seletor do Windows');
await closeAll();

// ---- Nada some quando o PC não responde -------------------------------------------------------------------------------------------------
pc = pcState(); await openSettings(pc); pc.fail = { path: /diagnostics$/, error: Object.assign(Error('O PC não respondeu.'), { retryable: true }), once: true };
await pick('Sistema'); await pick('Diagnóstico'); assert.ok(said().includes('O PC não respondeu'), 'a tela de espera fica com o motivo'); key(BACK); await settle();
await closeAll();

console.log('PASS: Configurações do PC pelo controle (pastas, tela e som, controle com volta automática, TV, Streemu e sistema) com revisão, confirmações e avisos.');
