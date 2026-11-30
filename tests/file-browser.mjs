import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { loadUi } from './helpers/fake-dom.mjs';

// Navegador de pastas e arquivos do controle (fase 2), sem navegador e sem PC: o "PC" é um objeto que responde às rotas /api/files/*.
const FILES = ['tv/ui-stack.js', 'tv/ui-controls.js', 'tv/file-browser.js'];
const { ctx, ui, document, key, tick, flush } = loadUi(FILES);
const FB = ctx.SPFileBrowser;
const UP = 38, DOWN = 40, LEFT = 37, RIGHT = 39, OK = 13, BACK = 10009, ACTION1 = 1002, L1 = 1003, MENU = 1007, TOP = 1001;
const settle = async () => { for (let i = 0; i < 6; i++) await flush(); };
const folder = (parent, name) => ({ name, path: parent.replace(/\\$/, '') + '\\' + name, type: 'folder' });
const file = (parent, name, size) => ({ name, path: parent.replace(/\\$/, '') + '\\' + name, type: 'file', size });

function pc(extra = {}) {
  const state = { calls: [], fail: null, hold: null, remembered: [], cleared: 0, previews: [] };
  const tree = {
    'D:\\': { parent: null, items: [folder('D:\\', 'Jogos')] },
    'D:\\Jogos': { parent: 'D:\\', items: [folder('D:\\Jogos', 'Alpha'), folder('D:\\Jogos', 'Beta'), { ...folder('D:\\Jogos', 'Atalho'), disabled: true, reason: 'atalho que sai deste PC' },
      file('D:\\Jogos', 'game.exe', 1536000), { ...file('D:\\Jogos', 'unins000.exe', 900), reason: 'parece instalador ou auxiliar' }, file('D:\\Jogos', 'capa.png', 2048), file('D:\\Jogos', 'capa2.png', 4096)] },
    'D:\\Jogos\\Alpha': { parent: 'D:\\Jogos', items: [] },
    'D:\\Jogos\\Beta': { parent: 'D:\\Jogos', items: [folder('D:\\Jogos\\Beta', 'Dados')] },
    'D:\\Jogos\\Beta\\Dados': { parent: 'D:\\Jogos\\Beta', items: [] },
    ...extra.tree
  };
  const places = { places: [{ id: 'recent:0', label: 'Jogos', path: 'D:\\Jogos', group: 'recent' }, { id: 'drive:1', label: 'Disco D (D:)', path: 'D:\\', group: 'drive' }], last: extra.last || {}, hasRecent: true };
  const call = (path, payload) => {
    state.calls.push([path, payload]);
    const answer = () => {
      if (state.fail) throw state.fail;
      if (path === '/api/files/places') return JSON.parse(JSON.stringify({ ...places, hasRecent: places.hasRecent && !state.cleared }));
      if (path === '/api/files/recent/clear') { state.cleared++; return { cleared: true }; }
      if (path === '/api/files/remember') { if (extra.rememberFails) throw Object.assign(Error('O PC ainda está lendo outra pasta.'), { status: 429, code: 'busy' }); state.remembered.push(payload); return { saved: true }; }
      if (path === '/api/files/preview') { state.previews.push(payload.path); if (extra.previewFails) throw Object.assign(Error('Este formato não tem prévia aqui.'), { status: 415 }); return { type: 'image/jpeg', data: 'QUJD', width: 4, height: 3 }; }
      if (path === '/api/files/list') {
        const node = tree[payload.path]; if (!node) throw Object.assign(Error('Essa pasta não existe mais. Volte e escolha outra.'), { status: 404 });
        let items = node.items.filter(item => payload.kind !== 'folder' || item.type === 'folder');
        if (payload.kind === 'executable') items = items.filter(item => item.type === 'folder' || /\.exe$/i.test(item.name));
        if (payload.kind === 'image') items = items.filter(item => item.type === 'folder' || /\.png$/i.test(item.name));
        let next = null;
        if (extra.pageSize) { const from = payload.cursor ? Number(payload.cursor) : 0; next = from + extra.pageSize < items.length ? String(from + extra.pageSize) : null; items = items.slice(from, from + extra.pageSize); }
        return { path: payload.path, parent: node.parent, root: payload.path.slice(0, 3), driveLabel: 'Disco D (D:)', items, next, truncated: false, total: items.length };
      }
      throw Error('rota inesperada ' + path);
    };
    return new Promise((resolve, reject) => { const run = () => { try { resolve(answer()); } catch (e) { reject(e); } }; if (state.hold) state.hold.push(run); else run(); });
  };
  state.call = call; state.release = () => { const held = state.hold; state.hold = null; held.forEach(run => run()); };
  return state;
}
const same = (a, b, message) => assert.equal(JSON.stringify(a), JSON.stringify(b), message);
const active = () => document.activeElement;
const pane = name => document.body.querySelector('.fb-' + name);
const labels = (name = 'files') => [...pane(name).querySelectorAll('.ui-option')].map(b => b.querySelector('.ui-option-label').textContent);
const focusedLabel = () => { const node = active(); const label = node && node.querySelector && node.querySelector('.ui-option-label'); return label ? label.textContent : null; };
const stateText = () => document.body.querySelector('.fb-state').textContent;
const hints = () => [...document.body.querySelectorAll('.ui-hint')].map(b => b.querySelector('.ui-hint-label').textContent);
const hint = label => [...document.body.querySelectorAll('.ui-hint')].find(b => b.querySelector('.ui-hint-label').textContent === label);
const items = () => [...pane('files').querySelectorAll('.ui-option')];

// ---- Pasta: começa no último local, "Usar esta pasta" é o primeiro item e todo caminho tem botão ------------------------
let pcA = pc({ last: { folder: 'D:\\Jogos' } });
let result = FB.open({ kind: 'folder', title: 'Adicionar pasta de jogos', api: pcA.call }); let picked;
result.then(value => { picked = value; });
await settle();
assert.equal(ui.depth(), 1, 'o navegador é uma camada da pilha');
assert.equal(pcA.calls[0][0], '/api/files/places'); assert.equal(pcA.calls[1][0], '/api/files/list');
same(pcA.calls[1][1], { path: 'D:\\Jogos', kind: 'folder' }, 'abre no último local usado para este tipo');
assert.equal(document.body.querySelector('.fb-title').textContent, 'Adicionar pasta de jogos');
const filesNow = items().map(b => b.querySelector('.ui-option-label').textContent);
same(filesNow, ['Usar esta pasta', 'Alpha', 'Beta', 'Atalho'], 'pasta: só pastas, com "Usar esta pasta" no topo');
assert.equal(focusedLabel(), 'Usar esta pasta', 'o foco começa em "Usar esta pasta"');
assert.ok(items()[3].disabled, 'atalho que sai do PC aparece desligado, com o motivo');
assert.ok(items()[3].textContent.includes('atalho que sai deste PC'));
for (const label of ['Usar esta pasta', 'Locais e lista', 'Página ▲', 'Página ▼', 'Cancelar', 'Subir uma pasta']) assert.ok(hints().includes(label), 'rodapé tem o botão ' + label);
// Direções movem e pulam o item desligado; nas bordas o foco para.
key(DOWN); assert.equal(focusedLabel(), 'Alpha'); key(DOWN); assert.equal(focusedLabel(), 'Beta');
key(DOWN); assert.equal(focusedLabel(), 'Beta', 'o atalho desligado é pulado e a borda para');
// Confirmar entra na pasta; voltar sobe e devolve o foco à pasta de onde veio.
key(OK); await settle();
same(pcA.calls.at(-1), ['/api/files/list', { path: 'D:\\Jogos\\Beta', kind: 'folder' }]);
assert.equal(document.body.querySelector('.fb-path').textContent.includes('D:\\Jogos\\Beta'), true, 'o caminho aparece na tela');
assert.equal(focusedLabel(), 'Usar esta pasta');
key(BACK); await settle();
assert.equal(pcA.calls.at(-1)[1].path, 'D:\\Jogos'); assert.equal(focusedLabel(), 'Beta', 'voltar sobe uma pasta e o foco volta à pasta de onde veio');
assert.equal(ui.depth(), 1, 'subir uma pasta não fecha o navegador');
// Esquerda vai aos Locais; direita volta; confirmar num local abre a pasta.
key(LEFT); assert.equal(FB.active.pane, 'places'); assert.equal(focusedLabel(), 'Jogos');
key(DOWN); assert.equal(focusedLabel(), 'Disco D (D:)');
const before = pcA.calls.length; key(OK); await settle();
assert.equal(pcA.calls.length, before + 1); assert.equal(pcA.calls.at(-1)[1].path, 'D:\\'); assert.equal(FB.active.pane, 'items');
// Voltar na raiz do disco vai aos Locais; voltar de novo fecha sem escolher.
key(BACK); await settle(); assert.equal(FB.active.pane, 'places'); assert.equal(ui.depth(), 1);
key(BACK, { repeat: true }); assert.equal(ui.depth(), 1, 'voltar nunca repete');
key(BACK); await settle(); assert.equal(ui.depth(), 0, 'voltar nos Locais fecha'); assert.equal(picked, null, 'cancelar devolve null');
assert.equal(document.body.querySelector('.fb-root'), null, 'a tela some do documento');
assert.equal(pcA.remembered.length, 0, 'cancelar não grava recente');

// ---- Escolher a pasta: confirmar no primeiro item, atalho □/X/Y e botão do rodapé ----------------------------------------
async function openFolder(extra) {
  const state = pc({ last: { folder: 'D:\\Jogos' }, ...extra }); let value; const promise = FB.open({ kind: 'folder', api: state.call }); promise.then(v => { value = v; }); await settle();
  return { state, get value() { return value; } };
}
let session = await openFolder();
key(OK, { repeat: true }); assert.equal(ui.depth(), 1, 'confirmar mantido apertado não escolhe'); // o repeat não conta
key(OK); await settle();
assert.equal(session.value, 'D:\\Jogos', 'confirmar em "Usar esta pasta" devolve a pasta aberta');
same(session.state.remembered, [{ path: 'D:\\Jogos', kind: 'folder' }], 'a escolha vira recente');
assert.equal(ui.depth(), 0);
// Guardar o recente falhou (PC ocupado): a escolha vale do mesmo jeito, mas a falha não some em silêncio: vai para o diagnóstico.
const reports = []; ctx.SPDiagnostics = { report: (code, error) => reports.push([code, error && error.message]) };
session = await openFolder({ rememberFails: true }); key(OK); await settle();
assert.equal(session.value, 'D:\\Jogos', 'a escolha vale mesmo sem guardar o recente'); assert.equal(session.state.remembered.length, 0);
assert.deepEqual(reports, [['file-browser-remember-failed', 'O PC ainda está lendo outra pasta.']], 'a falha ao guardar o recente é registrada no diagnóstico');
delete ctx.SPDiagnostics;
session = await openFolder(); key(ACTION1, { repeat: true }); assert.equal(ui.depth(), 1, '□/X/Y repetido não escolhe'); key(ACTION1); await settle(); assert.equal(session.value, 'D:\\Jogos', 'o atalho escolhe a pasta aberta');
session = await openFolder(); hint('Usar esta pasta').click(); await settle(); assert.equal(session.value, 'D:\\Jogos', 'o botão do rodapé faz o mesmo');
session = await openFolder(); key(MENU); await settle(); assert.equal(session.value, null, 'menu cancela'); assert.equal(ui.depth(), 0);
session = await openFolder(); hint('Cancelar').click(); await settle(); assert.equal(session.value, null, 'o botão cancelar fecha');
session = await openFolder(); key(RIGHT); key(DOWN); key(DOWN); items()[1].click(); await settle(); assert.equal(session.state.calls.at(-1)[1].path, 'D:\\Jogos\\Alpha', 'o mouse abre a pasta');
for (let i = 0; i < 4; i++) { key(BACK); await settle(); } assert.equal(ui.depth(), 0);

// ---- Foco exclusivo: o botão superior segue para o volume, o resto não vaza -----------------------------------------------
session = await openFolder();
const top = key(TOP); assert.equal(top.handled, false, 'o botão superior segue para o volume');
const ignored = key(65); assert.equal(ignored.handled, true, 'tecla qualquer não vaza para as telas de baixo');
key(MENU); await settle();

// ---- Executável: arquivos, aviso de instalador, tamanho e foco no que se escolhe -----------------------------------------
let pcB = pc({ last: { executable: 'D:\\Jogos' } }); let exe;
FB.open({ kind: 'executable', api: pcB.call, title: 'Escolher o executável do jogo' }).then(v => { exe = v; }); await settle();
same(items().map(b => b.querySelector('.ui-option-label').textContent), ['Alpha', 'Beta', 'Atalho', 'game.exe', 'unins000.exe']);
assert.ok(items()[3].textContent.includes('1,5 MB'), 'tamanho legível em português');
assert.ok(items()[4].textContent.includes('parece instalador ou auxiliar') && !items()[4].disabled, 'instalador só avisa; a escolha continua livre');
assert.ok(hints().includes('Abrir') && !hints().includes('Usar esta pasta'), 'só pasta tem "Usar esta pasta"');
key(DOWN); key(DOWN); assert.equal(focusedLabel(), 'game.exe', 'o atalho desligado é pulado'); assert.ok(hints().includes('Escolher'), 'o rodapé diz o que confirmar faz');
key(OK); await settle();
assert.equal(exe, 'D:\\Jogos\\game.exe'); same(pcB.remembered, [{ path: 'D:\\Jogos\\game.exe', kind: 'executable' }]);

// ---- Pasta vazia: voltar sobe em vez de fechar -----------------------------------------------------------------------
let pcC = pc({ last: { executable: 'D:\\Jogos\\Alpha' } }); let empty;
FB.open({ kind: 'executable', api: pcC.call }).then(v => { empty = v; }); await settle();
same(labels().filter(l => l.includes('Nada para escolher')).length, 1, 'pasta vazia diz que não há o que escolher');
assert.equal(FB.active.pane, 'items'); key(BACK); await settle();
assert.equal(pcC.calls.at(-1)[1].path, 'D:\\Jogos', 'voltar numa pasta vazia sobe uma pasta'); assert.equal(ui.depth(), 1);
key(MENU); await settle(); assert.equal(empty, null);

// ---- Erro: mensagem do PC, nada muda de lugar, e a pessoa pode voltar -------------------------------------------------------
let pcD = pc({ last: { folder: 'D:\\Jogos' } }); FB.open({ kind: 'folder', api: pcD.call }); await settle();
key(DOWN); pcD.fail = Object.assign(Error('O Windows não deixa abrir essa pasta (sem permissão). Volte e escolha outra.'), { status: 409, code: 'denied' });
key(OK); await settle();
assert.ok(stateText().includes('sem permissão'), 'o motivo e a próxima ação aparecem'); assert.ok(document.body.querySelector('.fb-state').classList.contains('error'));
assert.equal(focusedLabel(), 'Alpha', 'o foco continua onde estava'); assert.ok(document.body.querySelector('.fb-path').textContent.endsWith('D:\\Jogos'));
pcD.fail = Object.assign(Error('x'), { status: 403 }); key(DOWN); key(OK); await settle();
assert.ok(stateText().includes('não reconheceu esta janela'), 'recusa de sessão ganha uma orientação própria');
pcD.fail = null; key(OK); await settle(); assert.ok(!document.body.querySelector('.fb-state').classList.contains('error'), 'o erro some quando a leitura volta a funcionar');
key(MENU); await settle();

// ---- Leitura lenta: confirmar repetido não abre duas vezes e voltar cancela a leitura -----------------------------------------
let pcE = pc({ last: { folder: 'D:\\Jogos' } }); FB.open({ kind: 'folder', api: pcE.call }); await settle();
key(DOWN); const calls = pcE.calls.length; pcE.hold = [];
key(OK); key(OK); key(OK); assert.equal(pcE.calls.length, calls + 1, 'enquanto lê, confirmar não faz outra chamada'); assert.equal(stateText(), 'Lendo a pasta…');
key(BACK); assert.equal(ui.depth(), 1, 'voltar durante a leitura só cancela a leitura'); assert.equal(stateText(), '');
pcE.release(); await settle(); assert.equal(focusedLabel(), 'Alpha', 'a resposta atrasada não muda a tela');
assert.ok(document.body.querySelector('.fb-path').textContent.endsWith('D:\\Jogos'));
key(MENU); await settle();

// ---- Páginas: "Mostrar mais" junta a próxima página sem perder o lugar ------------------------------------------------------
let pcF = pc({ last: { executable: 'D:\\Jogos' }, pageSize: 3 }); FB.open({ kind: 'executable', api: pcF.call }); await settle();
assert.equal(items().at(-1).querySelector('.ui-option-label').textContent, 'Mostrar mais');
key(DOWN); key(DOWN); key(DOWN); assert.equal(focusedLabel(), 'Mostrar mais'); key(OK); await settle();
same(pcF.calls.at(-1)[1], { path: 'D:\\Jogos', kind: 'executable', cursor: '3' });
assert.equal(focusedLabel(), 'game.exe', 'o foco vai ao primeiro item novo'); key(MENU); await settle();

// ---- Imagem: prévia só do item em foco, com espera e sem resposta velha ---------------------------------------------------------
let pcG = pc({ last: { image: 'D:\\Jogos' } }); FB.open({ kind: 'image', api: pcG.call }); await settle();
assert.ok(document.body.querySelector('.fb-body').classList.contains('with-preview'));
key(DOWN); key(DOWN); assert.equal(focusedLabel(), 'capa.png'); key(DOWN); assert.equal(focusedLabel(), 'capa2.png');
tick(100); await settle(); same(pcG.previews, [], 'passando rápido não pede prévia');
tick(300); await settle(); same(pcG.previews, ['D:\\Jogos\\capa2.png'], 'só o item parado pede a prévia');
const picture = document.body.querySelector('.fb-preview-image'); assert.equal(picture.hidden, false); assert.equal(picture.src, 'data:image/jpeg;base64,QUJD');
key(UP); assert.equal(picture.hidden, true, 'ao mudar de item a prévia velha some'); key(MENU); await settle();
let pcH = pc({ last: { image: 'D:\\Jogos' }, previewFails: true }); FB.open({ kind: 'image', api: pcH.call }); await settle();
key(DOWN); key(DOWN); tick(300); await settle();
assert.ok(document.body.querySelector('.fb-preview-note').textContent.includes('não tem prévia'), 'sem prévia, a pessoa ainda pode escolher'); assert.equal(focusedLabel(), 'capa.png');
key(OK); await settle(); assert.equal(ui.depth(), 0, 'confirmar escolhe a imagem mesmo sem prévia');

// ---- Locais: limpar recentes -------------------------------------------------------------------------------------------------------
let pcI = pc(); FB.open({ kind: 'folder', api: pcI.call }); await settle();
assert.equal(FB.active.pane, 'places', 'sem último local, abre nos Locais'); same(labels('places'), ['Jogos', 'Disco D (D:)', 'Limpar recentes']);
key(DOWN); key(DOWN); assert.equal(focusedLabel(), 'Limpar recentes'); key(OK); await settle();
assert.equal(pcI.cleared, 1); same(labels('places'), ['Jogos', 'Disco D (D:)'], 'depois de limpar, o item some'); assert.equal(stateText(), 'Recentes limpos.'); key(MENU); await settle();

// ---- Local que não existe mais: cai nos Locais com o motivo; um navegador por vez ------------------------------------------------------
let pcJ = pc({ last: { folder: 'D:\\Sumiu' } }); FB.open({ kind: 'folder', api: pcJ.call }); await settle();
assert.equal(FB.active.pane, 'places'); assert.ok(stateText().includes('não existe mais'));
assert.equal(await FB.open({ kind: 'folder', api: pcJ.call }), null, 'um segundo navegador não abre por cima'); assert.equal(ui.depth(), 1);
key(MENU); await settle(); assert.equal(ui.depth(), 0);
await assert.rejects(() => FB.open({ kind: 'folder' }), /conexão/, 'sem conexão com o PC avisa em vez de abrir vazio');
assert.equal(FB.formatSize(1536000), '1,5 MB'); assert.equal(FB.formatSize(900), '900 B');

// ---- Texto: nada de seletor do Windows, input nem select nesta tela -------------------------------------------------------------
const source = readFileSync('tv/file-browser.js', 'utf8');
assert.ok(!source.includes('/api/hub/pick') && !/createElement\(['"](input|select|textarea)['"]\)/.test(source));
console.log('PASS: navegador de pastas e arquivos do controle (pastas, executáveis, imagens, erros, leitura lenta, páginas e locais).');
