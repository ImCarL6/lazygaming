import assert from 'node:assert/strict';
import { loadUi } from './helpers/fake-dom.mjs';

// Central dentro do app (fase 3 do controle): biblioteca e cadastro só com direções, confirmar e voltar.
// Sem navegador e sem PC: o "PC" é um objeto que responde às rotas /api/hub/*, o teclado e o navegador de arquivos são respostas combinadas.
const FILES = ['tv/ui-stack.js', 'tv/ui-controls.js', 'tv/central.js', 'tv/central-gallery.js', 'tv/central-library.js', 'tv/central-add.js'];
const { ctx, ui, document, key, flush, sounds } = loadUi(FILES);
const C = ctx.SPCentral;
const UP = 38, DOWN = 40, LEFT = 37, RIGHT = 39, OK = 13, BACK = 10009, ACTION1 = 1002, L1 = 1003, R1 = 1004, L2 = 1005, R2 = 1006;
const settle = async () => { for (let i = 0; i < 12; i++) await flush(); };
const same = (a, b, message) => assert.equal(JSON.stringify(a), JSON.stringify(b), message);

function game(id, name, extra = {}) {
  return { id, name, origin: 'Cadastro local', executable: 'D:\\Jogos\\' + name + '\\' + name + '.exe', folder: 'D:\\Jogos\\' + name, contentPath: '', available: true, enabled: true,
    cover: '/art/' + id + '/cover.jpg?v=1', backdrop: '/art/' + id + '/backdrop.jpg?v=1', wallpaper: null, metadata: null, ...extra };
}
function registration(g) { return { id: g.id, name: g.name, executable: g.executable, folder: g.folder, contentPath: g.contentPath, available: g.available, reason: g.available ? '' : 'O executável não foi encontrado.' }; }

function pc() {
  const state = { calls: [], games: [game('aaa', 'Alpha'), game('bbb', 'Beta', { available: false }), game('ccc', 'Gamma', { origin: 'Steam' })], notice: '', hold: null, fail: null, custom: {}, scans: 0, notes: [] };
  state.registrations = () => state.games.filter(g => g.origin === 'Cadastro local').map(registration);
  state.snapshot = () => JSON.parse(JSON.stringify({ preferences: { revision: 3, excluded: [] }, busy: false, notice: state.notice, lastScan: null, nextScan: null, folders: [], games: state.games, registrations: state.registrations(), notes: state.notes }));
  state.writes = () => state.calls.filter(c => c.method === 'POST' && !/^\/api\/hub$/.test(c.path));
  state.call = (path, payload, limit) => {
    state.calls.push({ path, payload, limit, method: payload === undefined ? 'GET' : 'POST' });
    const answer = () => {
      if (state.fail && state.fail.path.test(path)) { const f = state.fail; if (f.apply) f.apply(); if (f.once) state.fail = null; throw f.error; }
      let found;
      if (path === '/api/hub') return state.snapshot();
      if (path === '/api/hub/scan') { state.scans++; return state.snapshot(); }
      if ((found = /^\/api\/games\/([^/]+)\/settings$/.exec(path))) {
        const g = state.games.find(x => x.id === found[1]);
        if (payload === undefined) return { name: g.name, originalName: state.custom[g.id] ? state.custom[g.id].original : g.name, metadata: g.metadata, customName: state.custom[g.id] ? g.name : null };
        if (payload.name) { state.custom[g.id] = { original: g.name }; g.name = payload.name; } else if (state.custom[g.id]) { g.name = state.custom[g.id].original; delete state.custom[g.id]; }
        return { saved: true };
      }
      if ((found = /^\/api\/hub\/games\/([^/]+)\/enabled$/.exec(path))) { state.games.find(x => x.id === found[1]).enabled = payload.enabled; return state.snapshot(); }
      if ((found = /^\/api\/hub\/games\/([^/]+)\/wallpaper$/.exec(path))) { state.games.find(x => x.id === found[1]).wallpaper = payload.wallpaperId ? { id: payload.wallpaperId, width: 3840, height: 2160, source: 'Wallhaven', title: 'Fundo' } : null; return state.snapshot(); }
      if (path === '/api/hub/repair') { const g = state.games.find(x => x.id === payload.id); g.executable = payload.executable; g.contentPath = payload.contentPath; g.available = true; return state.snapshot(); }
      if (path === '/api/hub/import') { if (payload.manifest) { state.games.push(game('man', 'Manifesto')); return state.snapshot(); } const g = game('new' + state.games.length, payload.title, { executable: payload.executable }); state.games.push(g); state.notice = 'Jogo adicionado. ' + payload.title; return state.snapshot(); }
      if (path.startsWith('/api/hub/catalog/search')) return { matches: [{ id: 'steam-1', metadata: { title: 'Alpha Quest', year: 2020, platforms: ['PC'], developers: ['Estúdio'], description: 'Um jogo.', source: 'steam', sourceUrl: 'https://store.steampowered.com/app/1' }, cover: '/api/hub/catalog/art/steam-1/cover', backdrop: null }], warnings: [], cached: false };
      if (path.startsWith('/api/hub/catalog/details')) return { id: 'steam-1', metadata: { title: 'Alpha Quest', year: 2020, platforms: ['PC'], developers: ['Estúdio'], publishers: [], genres: ['Ação'], description: 'Um jogo.', source: 'steam', sourceUrl: 'https://store.steampowered.com/app/1' }, cover: '/api/hub/catalog/art/steam-1/cover', backdrop: null };
      if (path.startsWith('/api/hub/wallpapers/search')) return { images: [{ id: 'wp-' + 'a'.repeat(32), thumbnail: '/api/hub/wallpapers/image/wp-' + 'a'.repeat(32) + '/thumbnail', preview: '/api/hub/wallpapers/image/wp-' + 'a'.repeat(32) + '/full', width: 3840, height: 2160, source: 'Wallhaven', artist: '', license: '', sourceUrl: '', title: 'Imagem' }], hasMore: false, warnings: [], cached: false };
      if (path === '/api/files/list') { if (state.missing && state.missing.includes(payload.path)) throw Object.assign(Error('Essa pasta não existe mais.'), { status: 404 }); return { path: payload.path, items: [] }; }
      throw Error('rota inesperada ' + path);
    };
    return new Promise((resolve, reject) => { const run = () => { try { resolve(answer()); } catch (e) { reject(e); } }; if (state.hold) state.hold.push(run); else run(); });
  };
  return state;
}

const keyboard = { queue: [], opened: [], open(options) { keyboard.opened.push(options); const next = keyboard.queue.shift(); return new Promise(resolve => { if (next && next.pick && options.onPick) options.onPick(next.pick, ''); resolve(next === undefined ? null : next.pick ? '' : next.text !== undefined ? next.text : next); }); } };
const paths = { queue: [], asked: [] };
const pickPath = async options => { paths.asked.push(options); const next = paths.queue.shift(); return next === undefined ? null : next; };
let host, refreshed = 0;
function setup(state) {
  host = state; keyboard.queue.length = 0; keyboard.opened.length = 0; paths.queue.length = 0; paths.asked.length = 0; refreshed = 0;
  C.configure({ api: state.call, pickPath, keyboard, refresh: async () => { refreshed++; }, brand: 'Streemu Play' });
}
const $ = cls => document.body.querySelector('.' + cls);
const within = (cls, inner) => { const root = $(cls); return root ? root.querySelector('.' + inner) : null; };
const opts = cls => [...$(cls).querySelectorAll('.ui-option')];
const active = () => document.activeElement;
const label = node => { const l = node && node.querySelector && node.querySelector('.ui-option-label'); return l ? l.textContent : null; };
const focusedLabel = () => label(active());
const hints = () => [...document.body.querySelectorAll('.ui-hint')].map(b => b.querySelector('.ui-hint-label').textContent);
const stateText = () => [...document.body.querySelectorAll('.ct-state')].map(n => n.textContent).filter(Boolean).pop() || '';
const roots = () => document.body.querySelectorAll('.ct-root').length;
const move = async (code, times = 1) => { for (let i = 0; i < times; i++) key(code); await settle(); };
async function goTo(text) {
  // Anda para baixo, para cima e para os lados (as ferramentas ficam numa linha): o item pode estar em qualquer direção.
  for (const code of [DOWN, UP, RIGHT, LEFT]) for (let i = 0; i < 20 && focusedLabel() !== text; i++) key(code);
  assert.equal(focusedLabel(), text, 'chegou em ' + text);
}
async function open(state, tab = 'library') {
  setup(state); const done = C.open({ tab, origin: null }); await settle(); await done; await settle();
}
async function closeAll() { for (let i = 0; i < 10 && ui.depth(); i++) { key(BACK); await settle(); const confirm = document.body.querySelector('.ui-confirm-yes'); if (confirm) { key(RIGHT); key(OK); await settle(); } } ui.clear(); }

// ---- Abre na biblioteca: lê o estado com prazo próprio, mostra controles e jogos; todo atalho tem botão -----------------
let pcA = pc(); await open(pcA);
assert.equal(ui.depth(), 1, 'a Central é uma camada da pilha');
assert.equal(pcA.calls[0].path, '/api/hub'); assert.equal(pcA.calls[0].limit, 15000, '/api/hub tem prazo próprio');
assert.equal(document.body.querySelector('.ct-title').textContent, 'Biblioteca de jogos');
let rows = opts('ct-library').map(label);
same(rows, ['Buscar jogo', 'Mostrar', 'Buscar jogos instalados', 'Alpha', 'Beta', 'Gamma'], 'controles primeiro, depois os jogos');
assert.equal(focusedLabel(), 'Alpha', 'o foco começa no primeiro jogo');
same(hints(), ['Abrir', 'Abas', 'Fechar'], 'rodapé enxuto: só o essencial, com L1 e R1 num item só');
const tabsHint = [...document.body.querySelectorAll('.ui-hint')].find(b => b.querySelector('.ui-hint-label').textContent === 'Abas');
same([...tabsHint.querySelectorAll('.ui-hint-glyph')].map(g => g.getAttribute('data-pad')), ['l1', 'r1'], 'Abas mostra L1 e R1 juntos');
assert.equal(document.body.querySelector('.ct-count').textContent, '3 jogos · 1 precisa de atenção', 'a contagem mostra quantos precisam de atenção');
const rowOf = name => opts('ct-library').find(b => label(b) === name);
assert.ok(rowOf('Beta').querySelector('.ct-badge.warn').textContent === 'Precisa de atenção', 'o jogo com problema tem etiqueta colorida');
assert.ok(rowOf('Gamma').querySelector('.ct-badge.origin').textContent === 'Steam', 'a origem aparece como etiqueta discreta');
assert.equal(rowOf('Alpha').querySelector('.ct-initial').textContent, 'A', 'a capa tem a inicial como reserva');
assert.equal(rowOf('Alpha').querySelector('.ct-image').src, '/art/aaa/cover.jpg?v=1', 'a capa do jogo vira miniatura');
assert.equal(opts('ct-library').filter(b => b.querySelector('.ct-badge.muted')).length, 0, 'nenhum jogo oculto ainda');
assert.equal(rowOf('Buscar jogos instalados').querySelector('[data-pad]').getAttribute('data-pad'), 'action1', 'a ferramenta mostra o botão do atalho');
assert.equal(rowOf('Buscar jogo').querySelector('[data-pad]').getAttribute('data-pad'), 'menu');
assert.equal(document.body.querySelector('.ct-ignored').hidden, true, 'sem avisos, a linha de itens ignorados some');

// ---- Blocos: ▲ no primeiro jogo vai às ferramentas, ◀ ▶ andam nelas e ▼ volta ao jogo em que estava -------------------------
key(UP); assert.equal(focusedLabel(), 'Buscar jogo', 'de cima da lista, o foco vai às ferramentas');
key(RIGHT); assert.equal(focusedLabel(), 'Mostrar'); key(RIGHT); assert.equal(focusedLabel(), 'Buscar jogos instalados'); key(RIGHT); assert.equal(focusedLabel(), 'Buscar jogos instalados', 'as bordas param');
key(UP); assert.equal(focusedLabel(), 'Buscar jogos instalados', 'nada acima das ferramentas');
key(DOWN); assert.equal(focusedLabel(), 'Alpha', 'descer volta à lista');
key(DOWN); key(RIGHT); key(LEFT); assert.equal(focusedLabel(), 'Beta', 'nos jogos, ◀ ▶ não fazem nada');
key(UP); key(UP); key(DOWN); assert.equal(focusedLabel(), 'Alpha');
key(UP); key(LEFT); key(LEFT); assert.equal(focusedLabel(), 'Buscar jogo');
key(DOWN); assert.equal(focusedLabel(), 'Alpha');

// ---- Abas: L1/R1 trocam; repetir o botão não troca de novo ---------------------------------------------------------------------
key(R1); await settle(); assert.equal(document.body.querySelector('.ct-title').textContent, 'Adicionar jogo');
key(R1, { repeat: true }); await settle(); assert.equal(document.body.querySelector('.ct-title').textContent, 'Adicionar jogo', 'segurar R1 não troca de novo');
key(L1); await settle(); assert.equal(document.body.querySelector('.ct-title').textContent, 'Biblioteca de jogos');
assert.equal(focusedLabel(), 'Alpha', 'ao voltar à aba, o foco volta ao item');

// ---- Filtro "Mostrar" por uma tela de escolha --------------------------------------------------------------------------------
await goTo('Mostrar'); key(OK); await settle();
assert.equal(roots(), 2, 'a escolha abre por cima');
assert.equal(focusedLabel(), 'Todos os jogos');
await move(DOWN); assert.equal(focusedLabel(), 'Precisam de atenção'); key(OK); await settle();
rows = opts('ct-library').map(label);
same(rows, ['Buscar jogo', 'Mostrar', 'Buscar jogos instalados', 'Beta'], 'só os que precisam de atenção');
assert.equal(focusedLabel(), 'Mostrar', 'o foco volta ao controle de onde saiu');
assert.equal(document.body.querySelector('.ct-count').textContent, '1 jogo de 3 · 1 precisa de atenção');
await goTo('Mostrar'); key(OK); await settle(); await move(DOWN); key(OK); await settle(); // Jogos locais
assert.equal(opts('ct-library').map(label).includes('Gamma'), false, 'jogos locais não trazem os da Steam');
await goTo('Mostrar'); key(OK); await settle(); key(UP, {}); key(UP); key(UP); key(OK); await settle(); // volta para Todos
assert.equal(opts('ct-library').length, 6);

// ---- Busca: resultados no teclado abrem o jogo --------------------------------------------------------------------------------
await goTo('Buscar jogo'); keyboard.queue.push({ pick: { label: 'Alpha', id: 'aaa' } }); key(OK); await settle();
const searchOptions = keyboard.opened.at(-1);
assert.equal(searchOptions.mode, 'search'); assert.equal(searchOptions.minSearch, 1); assert.ok(searchOptions.resultsNote && searchOptions.emptyNote, 'a busca tem textos próprios');
same(searchOptions.search('al').map(r => r.id), ['aaa'], 'busca local pelo nome, sem acento nem caixa');
same(searchOptions.search('GAM').map(r => r.id), ['ccc']);
assert.equal(document.body.querySelector('.ct-game') !== null, true, 'escolher o resultado abre a tela do jogo');
assert.equal(within('ct-game', 'ct-title').textContent, 'Alpha');
// Voltar fecha só a tela do jogo
key(BACK); await settle(); assert.equal(document.body.querySelector('.ct-game'), null); assert.equal(ui.depth(), 1);
// Busca por texto filtra a lista
await goTo('Buscar jogo'); keyboard.queue.push({ text: 'bet' }); key(OK); await settle();
same(opts('ct-library').map(label).slice(3), ['Beta']);
await goTo('Buscar jogo'); keyboard.queue.push({ text: '' }); key(OK); await settle();
assert.equal(opts('ct-library').length, 6, 'busca vazia mostra tudo');

// ---- Buscar jogos instalados: uma chamada; segurar o botão não repete -----------------------------------------------------------------
await goTo('Buscar jogos instalados'); key(OK); key(OK, { repeat: true }); key(ACTION1, { repeat: true }); await settle();
assert.equal(pcA.scans, 1, 'uma busca só, mesmo com o botão repetindo');
assert.equal(pcA.calls.find(c => c.path === '/api/hub/scan').limit, 30000, 'a busca tem prazo próprio');
assert.ok(stateText().startsWith('Busca concluída'), 'avisa o resultado');
key(ACTION1); await settle(); assert.equal(pcA.scans, 2, 'o atalho Quadrado faz a mesma busca');

// ---- Tela do jogo: nome, ocultar, fundo, restaurar -----------------------------------------------------------------------------------
await goTo('Alpha'); key(OK); await settle();
assert.equal(within('ct-game', 'ct-title').textContent, 'Alpha');
let gameRows = () => opts('ct-game').map(label);
same(gameRows(), ['Nome na biblioteca', 'Verificar instalação', 'Ocultar do launcher', 'Escolher fundo', 'Corrigir executável'], 'sem conteúdo nem restaurar nome por enquanto');
const infoText = () => within('ct-game', 'ct-side').textContent;
assert.ok(infoText().includes('D:\\Jogos\\Alpha\\Alpha.exe'), 'o caminho aparece como texto');
// Renomear: o teclado traz sugestões e valida vazio; salvar chama a rota certa uma vez
keyboard.queue.push({ text: 'Alpha Remastered' }); key(OK); await settle();
const nameOptions = keyboard.opened.at(-1);
assert.equal(nameOptions.maxLength, 120); assert.ok(nameOptions.validate('   ').length > 0, 'nome vazio é recusado'); assert.equal(nameOptions.validate('Ok'), '');
const nameCall = pcA.writes().filter(c => /settings$/.test(c.path));
assert.equal(nameCall.length, 1); same(nameCall[0].payload, { name: 'Alpha Remastered' }); assert.equal(nameCall[0].limit, 15000);
assert.equal(within('ct-game', 'ct-title').textContent, 'Alpha Remastered', 'a tela mostra o nome novo');
assert.ok(gameRows().includes('Restaurar o nome original'), 'com nome próprio aparece restaurar');
await goTo('Restaurar o nome original'); key(OK); await settle();
same(pcA.writes().filter(c => /settings$/.test(c.path)).at(-1).payload, { name: null }, 'restaurar manda nome nulo');
assert.equal(within('ct-game', 'ct-title').textContent, 'Alpha');
// Ocultar e mostrar
await goTo('Ocultar do launcher'); key(OK); await settle();
same(pcA.writes().filter(c => /enabled$/.test(c.path)).at(-1).payload, { enabled: false });
assert.ok(gameRows().includes('Mostrar no launcher')); assert.ok(infoText().includes('Oculto'), 'o painel diz que está oculto');
assert.equal(opts('ct-game').find(b => label(b) === 'Nome na biblioteca').disabled, true, 'oculto: renomear fica desligado, com a razão');
await goTo('Mostrar no launcher'); key(OK); await settle();
same(pcA.writes().filter(c => /enabled$/.test(c.path)).at(-1).payload, { enabled: true });
// Escolher fundo pela galeria: prévia em tela cheia, confirmar usa, grava
await goTo('Escolher fundo'); key(OK); await settle();
assert.ok(document.body.querySelector('.ct-gallery'), 'abre a galeria');
const wallCall = pcA.calls.find(c => c.path.startsWith('/api/hub/wallpapers/search')); assert.ok(wallCall.path.includes('gameId=aaa'), 'a busca de fundos usa o jogo'); assert.equal(wallCall.limit, 30000);
key(OK); await settle(); assert.ok(document.body.querySelector('.ct-preview'), 'confirmar numa imagem abre a prévia');
assert.ok(within('ct-preview', 'ct-caption').textContent.includes('3840 × 2160'), 'a prévia mostra tamanho e fonte como texto');
key(OK); await settle();
const wallWrite = pcA.writes().find(c => /wallpaper$/.test(c.path)); assert.ok(wallWrite && wallWrite.payload.wallpaperId.startsWith('wp-')); assert.equal(wallWrite.limit, 60000);
assert.ok(gameRows().includes('Restaurar o fundo automático'));
await goTo('Restaurar o fundo automático'); key(OK); await settle();
assert.equal(document.body.querySelector('.ui-confirm-yes') !== null, true, 'restaurar o fundo pede confirmação');
assert.equal(pcA.writes().filter(c => /wallpaper$/.test(c.path)).length, 1, 'ainda não gravou');
key(RIGHT); key(OK); await settle();
assert.equal(pcA.writes().filter(c => /wallpaper$/.test(c.path)).length, 2); assert.equal(pcA.writes().filter(c => /wallpaper$/.test(c.path)).at(-1).payload.wallpaperId, null);
// Voltar a cada nível: nunca repete
key(BACK, { repeat: true }); await settle(); assert.ok(document.body.querySelector('.ct-game'), 'voltar repetido não fecha nada');
key(BACK); await settle(); assert.equal(document.body.querySelector('.ct-game'), null);
await closeAll();

// ---- Corrigir instalação: pendente até salvar, com comparação e confirmação -------------------------------------------------------------
pcA = pc(); pcA.missing = ['D:\\Jogos\\Beta']; await open(pcA);
await goTo('Beta'); key(OK); await settle();
assert.equal(focusedLabel(), 'Corrigir executável', 'o cadastro com aviso abre já no conserto');
assert.ok(infoText().includes('O executável não foi encontrado.'), 'o motivo aparece como texto');
key(OK); await settle();
assert.ok(document.body.querySelector('.ct-repair'), 'abre a tela de correção');
assert.equal(focusedLabel(), 'Executável do jogo');
assert.equal(paths.asked.at(-1), undefined);
paths.queue.push('E:\\Novo\\Beta\\beta.exe'); key(OK); await settle();
assert.equal(paths.asked.at(-1).kind, 'executable'); assert.equal(paths.asked.at(-1).start, 'D:\\Jogos', 'abre na pasta mais próxima que existe');
assert.ok(document.body.querySelector('.ui-confirm-message').textContent.includes('beta.exe'), 'confirma o arquivo escolhido');
key(RIGHT); key(OK); await settle();
assert.equal(focusedLabel(), 'Salvar correção', 'depois de escolher, o foco vai a salvar');
assert.equal(pcA.writes().filter(c => c.path === '/api/hub/repair').length, 0, 'nada gravado ainda');
// Voltar com mudança pergunta antes de descartar; continuar mantém
key(BACK); await settle(); assert.ok(document.body.querySelector('.ui-confirm-yes'), 'pergunta antes de descartar'); key(OK); await settle(); // cancelar = continuar editando
assert.ok(document.body.querySelector('.ct-repair'), 'continuar editando mantém a tela');
key(OK); await settle(); // Salvar correção
assert.ok(document.body.querySelector('.ui-confirm-message').textContent.includes('Executável novo: E:\\Novo\\Beta\\beta.exe'));
key(RIGHT); key(OK, { repeat: true }); key(OK); await settle();
const repairs = pcA.writes().filter(c => c.path === '/api/hub/repair');
assert.equal(repairs.length, 1, 'salvou uma vez'); same(repairs[0].payload, { id: 'bbb', executable: 'E:\\Novo\\Beta\\beta.exe', contentPath: '' }); assert.equal(repairs[0].limit, 60000);
assert.equal(document.body.querySelector('.ct-repair'), null, 'fecha ao salvar');
assert.equal(within('ct-game', 'ct-title').textContent, 'Beta', 'o nome continua o mesmo');
await closeAll();
// Descartar de verdade
pcA = pc(); await open(pcA); await goTo('Beta'); key(OK); await settle();
paths.queue.push('E:\\X\\x.exe'); key(OK); await settle(); paths.queue.push('E:\\X\\x.exe'); key(OK); await settle(); key(RIGHT); key(OK); await settle();
key(BACK); await settle(); key(RIGHT); key(OK); await settle();
assert.equal(document.body.querySelector('.ct-repair'), null, 'descartar fecha a correção'); assert.equal(pcA.writes().filter(c => c.path === '/api/hub/repair').length, 0, 'descartar não grava');
await closeAll();

// ---- Tempo esgotado: confere o estado antes e nunca repete a gravação ---------------------------------------------------------------------
const timeout = () => Object.assign(Error('O PC demorou a responder.'), { retryable: true });
pcA = pc(); await open(pcA); await goTo('Alpha'); key(OK); await settle();
pcA.fail = { path: /enabled$/, error: timeout(), once: true, apply: () => { pcA.games[0].enabled = false; } };
await goTo('Ocultar do launcher'); key(OK); await settle();
assert.equal(pcA.writes().filter(c => /enabled$/.test(c.path)).length, 1, 'não tentou de novo');
assert.ok(gameRows().includes('Mostrar no launcher'), 'a mudança que já tinha chegado ao PC aparece');
// Sem confirmação: avisa e não repete
pcA.fail = { path: /enabled$/, error: timeout(), once: true };
await goTo('Mostrar no launcher'); key(OK); await settle();
assert.equal(pcA.writes().filter(c => /enabled$/.test(c.path)).length, 2, 'uma tentativa só');
assert.ok(stateText().includes('não deu para confirmar'), 'avisa que não confirmou: ' + stateText());
// Erro comum aparece como aviso e a tela continua
pcA.fail = { path: /scan$/, error: Object.assign(Error('Encerre o jogo antes de atualizar a biblioteca.'), { status: 409 }), once: true };
await goTo('Verificar instalação'); key(OK); await settle();
assert.ok(stateText().includes('Encerre o jogo'), 'o motivo do servidor aparece'); assert.ok(ui.depth() >= 2);
await closeAll();

// ---- Adicionar jogo -----------------------------------------------------------------------------------------------------------------------
pcA = pc(); await open(pcA, 'add');
assert.equal(document.body.querySelector('.ct-title').textContent, 'Adicionar jogo');
const addRows = () => opts('ct-add').map(label);
same(addRows(), ['Executável do jogo', 'Nome na biblioteca', 'Ficha do jogo', 'Capa', 'Fundo', 'Mais detalhes', 'Importar ficha pronta (.json)', 'Adicionar à biblioteca']);
assert.equal(opts('ct-add').at(-1).disabled, true, 'sem executável e nome, adicionar fica desligado');
assert.equal(focusedLabel(), 'Executável do jogo');
// Fechar sem preencher não pergunta nada
// Escolhe o executável: confirma arquivo e pasta, sugere o nome pelo arquivo
paths.queue.push('D:\\Jogos\\Cool_Game\\bin\\launcher.exe'); key(OK); await settle();
assert.equal(paths.asked.at(-1).kind, 'executable');
assert.ok(document.body.querySelector('.ui-confirm-message').textContent.includes('Arquivo: launcher.exe') && document.body.querySelector('.ui-confirm-message').textContent.includes('Pasta: D:\\Jogos\\Cool_Game\\bin'), 'confirma o arquivo e a pasta');
key(RIGHT); key(OK); await settle();
assert.ok(addRows().length === 8); assert.ok(within('ct-add', 'ct-side').textContent.includes('Cool Game'), 'o nome vem da pasta quando o arquivo é genérico');
// Cancelar a confirmação não muda nada
// Ficha: busca pelo nome, painel com a fonte, "Sem ficha" disponível
await goTo('Ficha do jogo'); key(OK); await settle();
assert.ok(document.body.querySelector('.ct-sheet'), 'abre a ficha');
assert.ok(pcA.calls.some(c => c.path.startsWith('/api/hub/catalog/search?query=Cool%20Game')), 'busca pelo nome sugerido');
assert.equal(pcA.calls.find(c => c.path.startsWith('/api/hub/catalog/search')).limit, 30000);
assert.ok(within('ct-sheet', 'ct-side').textContent.includes('Steam'), 'fonte da ficha como texto');
assert.equal(focusedLabel(), 'Alpha Quest (2020)');
key(OK); await settle();
assert.ok(within('ct-add', 'ct-side').textContent.includes('Alpha Quest'), 'a ficha preenche o nome (não foi editado)');
assert.ok(within('ct-add', 'ct-side').textContent.includes('2020'));
// Editar o nome marca como escolhido: trocar a ficha de novo não troca o nome
await goTo('Nome na biblioteca'); keyboard.queue.push({ text: 'Meu Jogo' }); key(OK); await settle();
await goTo('Ficha do jogo'); key(OK); await settle(); key(OK); await settle();
assert.ok(within('ct-add', 'ct-side').textContent.includes('Meu Jogo'), 'nome editado não é trocado pela ficha');
// Mais detalhes
await goTo('Mais detalhes'); key(OK); await settle();
assert.ok(document.body.querySelector('.ui-list'));
const detailLabels = [...[...document.body.querySelectorAll('.ct-root')].at(-1).querySelectorAll('.ui-option')].map(label);
assert.ok(detailLabels.includes('Descrição') && detailLabels.includes('Ano') && detailLabels.includes('Gêneros'));
key(DOWN); keyboard.queue.push({ text: '2021' }); key(OK); await settle();
assert.equal(keyboard.opened.at(-1).mode, 'number'); assert.equal(keyboard.opened.at(-1).min, 1900); assert.equal(keyboard.opened.at(-1).max, 2199);
key(ACTION1); await settle(); // Quadrado limpa o campo em foco
key(BACK); await settle();
// Capa e fundo local: um só fundo vale (galeria e imagem local se excluem)
await goTo('Capa'); key(OK); await settle(); paths.queue.push('D:\\Imagens\\capa.png'); key(OK); await settle();
assert.equal(paths.asked.at(-1).kind, 'image');
await goTo('Fundo'); key(OK); await settle(); key(DOWN); paths.queue.push('D:\\Imagens\\fundo.png'); key(OK); await settle();
assert.equal(paths.asked.at(-1).kind, 'image');
// Sair com o formulário preenchido pergunta antes de descartar
key(BACK); await settle(); assert.ok(document.body.querySelector('.ui-confirm-yes'), 'sair com o formulário preenchido pergunta'); key(OK); await settle();
assert.equal(ui.depth(), 1, 'continuar editando mantém a Central');
// Adicionar: payload igual ao da Central web, uma gravação só, formulário limpo
await goTo('Adicionar à biblioteca'); key(OK); key(OK, { repeat: true }); await settle();
const imports = pcA.writes().filter(c => c.path === '/api/hub/import');
assert.equal(imports.length, 1, 'uma gravação só');
const body = imports[0].payload;
assert.equal(body.title, 'Meu Jogo'); assert.equal(body.executable, 'D:\\Jogos\\Cool_Game\\bin\\launcher.exe'); assert.equal(body.catalogId, 'steam-1'); assert.equal(body.cover, 'D:\\Imagens\\capa.png');
assert.equal(body.backdrop, 'D:\\Imagens\\fundo.png'); assert.equal(body.wallpaperId, null); assert.equal(body.year, null, 'ano limpo vai como nulo'); assert.equal(body.developers, 'Estúdio'); assert.equal(body.genres, 'Ação');
assert.equal(imports[0].limit, 60000);
assert.ok(stateText().startsWith('Jogo adicionado.'), 'mostra o aviso do servidor');
assert.equal(focusedLabel(), 'Executável do jogo', 'formulário limpo, foco no começo'); assert.equal(refreshed > 0, true, 'o launcher atualiza a lista');
// Depois de adicionar, fechar não pergunta
key(BACK); await settle(); assert.equal(ui.depth(), 0, 'sem rascunho, fecha direto');

// ---- Adicionar: tempo esgotado, executável repetido e manifesto -----------------------------------------------------------------------------
pcA = pc(); await open(pcA, 'add');
paths.queue.push('D:\\Jogos\\Delta\\delta.exe'); key(OK); await settle(); key(RIGHT); key(OK); await settle();
await goTo('Adicionar à biblioteca'); pcA.fail = { path: /import$/, error: timeout(), once: true, apply: () => pcA.games.push(game('ddd', 'delta', { executable: 'D:\\Jogos\\Delta\\delta.exe' })) };
key(OK); await settle();
assert.equal(pcA.writes().filter(c => c.path === '/api/hub/import').length, 1, 'não repete depois do tempo esgotado');
assert.ok(stateText().startsWith('Jogo adicionado'), 'o jogo já estava no PC, então conta como adicionado: ' + stateText());
// Executável já cadastrado: avisa
paths.queue.push('D:\\Jogos\\Alpha\\Alpha.exe'); key(OK); await settle(); key(RIGHT); key(OK); await settle();
await goTo('Adicionar à biblioteca'); key(OK); await settle();
assert.ok(document.body.querySelector('.ui-confirm-title').textContent.includes('já está cadastrado'), 'avisa de executável repetido');
key(OK); await settle(); // cancelar
assert.equal(pcA.writes().filter(c => c.path === '/api/hub/import').length, 1, 'cancelar não grava');
await closeAll();
pcA = pc(); await open(pcA, 'add');
await goTo('Importar ficha pronta (.json)'); paths.queue.push('D:\\Fichas\\jogo.json'); key(OK); await settle();
assert.equal(paths.asked.at(-1).kind, 'manifest'); same(pcA.writes().at(-1).payload, { manifest: 'D:\\Fichas\\jogo.json' });
await closeAll();

// ---- Avisos da busca: uma linha só; o texto em português corrente só abre quando se confirma --------------------------------------------
pcA = pc(); pcA.notes = ['Steamworks Common Redistributables: componente/aplicativo fora da biblioteca de jogos', 'Outro App: componente/aplicativo fora da biblioteca de jogos'];
pcA.games[0].enabled = false; await open(pcA);
assert.ok(!$('ct-library').textContent.includes('componente/aplicativo'), 'o aviso cru do servidor não aparece na lista');
assert.equal(document.body.querySelector('.ct-notes'), null, 'não sobra bloco de texto no rodapé da lista');
assert.equal($('ct-ignored').hidden, false); assert.ok(opts('ct-library').map(label).includes('2 itens ignorados'), 'os avisos viram uma linha: N itens ignorados');
assert.ok(rowOf('Alpha').querySelector('.ct-badge.muted').textContent === 'Oculto', 'jogo oculto tem etiqueta própria');
await goTo('2 itens ignorados'); assert.equal(focusedLabel(), '2 itens ignorados', 'descendo da lista se chega à linha de itens ignorados');
key(UP); assert.equal(focusedLabel(), 'Gamma', 'subir volta ao último jogo'); key(DOWN);
key(OK); await settle();
const ignoredText = [...document.body.querySelectorAll('.ct-text')].at(-1);
assert.ok(ignoredText.textContent.includes('Steamworks Common Redistributables') && ignoredText.textContent.includes('Outro App'), 'a lista diz quais itens foram ignorados');
assert.ok(ignoredText.textContent.includes('não são jogos') && !ignoredText.textContent.includes('componente/aplicativo fora'), 'em português simples');
assert.equal(ui.depth(), 2, 'abre por cima, sem sair da Central');
key(BACK); await settle(); assert.equal(ui.depth(), 1); assert.equal(focusedLabel(), '2 itens ignorados', 'voltar devolve o foco à linha');
// Um aviso só usa o singular, e aviso que não é de componente aparece como veio
pcA.notes = ['Pasta X: sem permissão']; await settle(); C.adopt(pcA.snapshot()); await settle();
assert.ok(opts('ct-library').map(label).includes('1 item ignorado'));
await closeAll();

// ---- Regras gerais ----------------------------------------------------------------------------------------------------------------------------
assert.equal(ui.depth(), 0, 'tudo fechado no fim');
assert.ok(sounds.includes('confirm') && sounds.includes('move'), 'tem som de movimento e de confirmar');
// Quantidade e tamanho de itens nas listas de texto
assert.equal(C.joinItems(['a', 'b']), 'a; b'); same(C.splitItems(' a ; b ;; '), ['a', 'b']);
// Só rotas de imagem do próprio PC viram <img>
assert.equal(C.safeImage('https://evil.example/x.jpg', 'art'), null); assert.equal(C.safeImage('/api/hub/wallpapers/image/wp-1/full', 'wallpaper'), null); assert.ok(C.safeImage('/art/abc/cover.jpg?v=1', 'art'));
assert.equal(C.sourceHost('https://evil.example/'), ''); assert.equal(C.sourceHost('https://store.steampowered.com/app/1'), 'store.steampowered.com');
// Cada rota longa tem prazo próprio
assert.equal(C.limitFor('/api/hub/import'), 60000); assert.equal(C.limitFor('/api/hub/games/x/wallpaper'), 60000); assert.equal(C.limitFor('/api/hub/scan'), 30000); assert.equal(C.limitFor('/api/files/list'), undefined);

console.log('PASS: Central no app (biblioteca, jogo, correção, adicionar, ficha, fundo), prazos, tempo esgotado sem repetir gravação e voltar/confirmar sem repetir.');
