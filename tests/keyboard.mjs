import assert from 'node:assert/strict';
import { loadUi, button } from './helpers/fake-dom.mjs';

const FILES = ['tv/ui-stack.js', 'tv/ui-controls.js', 'tv/keyboard.js'];
const { ctx, ui, document, key, tick, flush, sounds } = loadUi(FILES);
const KB = ctx.SPKeyboard;
const is = (a, b, message) => assert.ok(a === b, message || 'elemento inesperado');
const DIRS = [37, 38, 39, 40];
const arr = x => [...x];
const same = (a, b, message) => assert.equal(JSON.stringify(a), JSON.stringify(b), message);

// ---- Caracteres: emoji e letra acentuada contam como um só ---------------------------------------------------------
const samples = { 'á': 1, 'é': 1, '👍🏽': 1, '👨‍👩‍👧': 1, '🇧🇷': 1, '\r\n': 1, 'ç': 1, 'ab': 2 };
for (const manual of [false, true]) {
  for (const [text, count] of Object.entries(samples)) assert.equal(KB.graphemes(text, manual).length, count, (manual ? 'plano B: ' : 'Intl: ') + JSON.stringify(text));
  same(arr(KB.graphemes('Pokémon 👍🏽!', manual)), ['P', 'o', 'k', 'é', 'm', 'o', 'n', ' ', '👍🏽', '!']);
}

// ---- Modelo: texto e cursor ----------------------------------------------------------------------------------------
function model(options = {}) { return KB.createModel(options); }
for (const manualSegments of [false, true]) {
  const m = model({ value: 'ação👍🏽é', manualSegments });
  assert.equal(m.cursor, m.value.length);
  m.moveCursor(-1); assert.equal(m.value.slice(m.cursor), 'é', 'cursor anda por caractere: letra com acento combinado é um só');
  m.moveCursor(-1); assert.equal(m.value.slice(m.cursor), '👍🏽é', 'cursor anda por caractere: emoji com tom de pele é um só');
  m.moveCursor(1); m.moveCursor(1); assert.equal(m.cursor, m.value.length); assert.equal(m.moveCursor(1), false, 'no fim o cursor para');
  assert.equal(m.backspace(), true); assert.equal(m.value, 'ação👍🏽', 'apagar remove a letra com acento combinado inteira');
  assert.equal(m.backspace(), true); assert.equal(m.value, 'ação', 'apagar remove o emoji inteiro, sem deixar metade');
  m.cursorTo(0); assert.equal(m.backspace(), false, 'no começo não há o que apagar');
  m.insert('X'); assert.equal(m.value, 'Xação'); m.moveCursor(1); m.moveCursor(1); m.insert('-'); assert.equal(m.value, 'Xaç-ão', 'digita no meio do texto');
  assert.equal(m.deleteForward(), true); assert.equal(m.value, 'Xaç-o');
}
// Limite em UTF-16, como no servidor.
const small = model({ value: '', maxLength: 5 });
for (const ch of 'abcde') assert.equal(small.insert(ch), true);
assert.equal(small.insert('f'), false); assert.ok(/Limite de 5/.test(small.error)); assert.equal(small.value, 'abcde');
const emoji = model({ value: 'abc', maxLength: 5 });
assert.equal(emoji.insert('👍🏽'), false, 'emoji de 4 unidades não cabe em 2 de folga e nunca entra pela metade'); assert.equal(emoji.value, 'abc');
assert.equal(emoji.paste('xy👍🏽z'), true); assert.equal(emoji.value, 'abcxy', 'colar corta no limite, sem partir um caractere'); assert.ok(emoji.error);
const setCut = model({ value: '', maxLength: 5 }); setCut.setValue('abc👍🏽z'); assert.equal(setCut.value, 'abc', 'setValue corta por grafema: o emoji que não cabe inteiro fica de fora'); assert.equal(setCut.cursor, 3);
const setFit = model({ value: '', maxLength: 5 }); setFit.setValue('ab👍🏽'); assert.equal(setFit.value, 'ab', 'e nunca deixa metade de um emoji'); setFit.setValue('abcdefg'); assert.equal(setFit.value, 'abcde');
const trimmed = model({ value: 'ab', maxLength: 6 }); trimmed.paste('cd👍🏽'); assert.equal(trimmed.value, 'abcd', 'emoji que não cabe inteiro fica de fora');
// Sem caracteres de controle; nova linha só no modo multilinha.
assert.equal(model({ value: '' }).paste('a\nb\u0007c'), true);
const one = model({ value: '' }); one.paste('a\nb\u0007c'); assert.equal(one.value, 'abc');
const many = model({ value: '', mode: 'multiline' }); many.paste('a\r\nb\u0007c'); assert.equal(many.value, 'a\nbc');
// Número: só dígitos, sinal e separador quando permitidos; mínimo e máximo na conclusão.
const n = model({ value: '', mode: 'number', allowNegative: true, decimal: true, min: 0.5, max: 10 });
assert.equal(n.insert('a'), false); assert.equal(n.insert('-'), true); assert.equal(n.insert('-'), false); assert.equal(n.insert('.'), true); assert.equal(n.insert('.'), false);
assert.ok(n.validate()); n.setValue('0.3'); assert.match(n.validate(), /mínimo/); n.setValue('11'); assert.match(n.validate(), /máximo/); n.setValue('4.5'); assert.equal(n.validate(), '');
const plainNumber = model({ value: '', mode: 'number' }); assert.equal(plainNumber.insert('-'), false); assert.equal(plainNumber.insert('.'), false); assert.equal(plainNumber.insert('7'), true);
// Maiúsculas: um toque vale uma letra, dois fixam, o terceiro solta. Acentos voltam às letras depois de um caractere.
const caps = model({ value: '' });
const keyById = (m, id) => m.grid().flat().find(k => k.id === id);
caps.cycleShift(); caps.typeKey(keyById(caps, 'c:a')); caps.typeKey(keyById(caps, 'c:b')); assert.equal(caps.value, 'Ab', 'um toque: só a próxima letra');
caps.cycleShift(); caps.cycleShift(); caps.typeKey(keyById(caps, 'c:c')); caps.typeKey(keyById(caps, 'c:d')); assert.equal(caps.value, 'AbCD', 'dois toques: fixo');
caps.cycleShift(); caps.typeKey(keyById(caps, 'c:e')); assert.equal(caps.value, 'AbCDe', 'terceiro toque solta');
caps.setLayer('accents'); assert.equal(caps.layer, 'accents'); caps.typeKey(keyById(caps, 'c:ã')); assert.equal(caps.value, 'AbCDeã'); assert.equal(caps.layer, 'letters', 'depois de uma letra acentuada, volta às letras');
caps.cycleShift(); caps.setLayer('accents'); caps.typeKey(keyById(caps, 'c:é')); assert.ok(caps.value.endsWith('É'), 'maiúscula também vale nas letras acentuadas');
caps.setLayer('symbols'); caps.typeKey(keyById(caps, 'c::')); caps.typeKey(keyById(caps, 'c:?')); assert.ok(caps.value.endsWith(':?'), 'símbolos ficam até a camada ser trocada'); assert.equal(caps.layer, 'symbols');

// ---- Todas as teclas existem e se alcançam só com as quatro direções ---------------------------------------------------
function snap(m) { return { focus: { ...m.focus }, desiredX: m.desiredX }; }
function restore(m, s) { m.focus = { ...s.focus }; m.desiredX = s.desiredX; }
function stateKey(m) { return m.focus.zone + ':' + m.focus.row + ':' + m.focus.item + ':' + Math.round(m.desiredX * 4); }
function route(m, targetId) {
  const start = snap(m), seen = new Set([stateKey(m)]); let frontier = [{ s: start, path: [] }]; let found = null;
  if (m.focused().id === targetId) return [];
  while (frontier.length && !found) {
    const next = [];
    for (const { s, path } of frontier) for (const k of DIRS) {
      restore(m, s); m.move(k); const id = stateKey(m);
      if (m.focused().id === targetId) { found = [...path, k]; break; }
      if (!seen.has(id)) { seen.add(id); next.push({ s: snap(m), path: [...path, k] }); }
    }
    frontier = next;
  }
  restore(m, start); return found;
}
const configs = [{ mode: 'text' }, { mode: 'search' }, { mode: 'multiline' }, { mode: 'number', allowNegative: true, decimal: true }];
for (const options of configs) {
  const m = model({ ...options, value: '', suggestions: ['Primeira sugestão', 'Segunda'] });
  m.results = [{ label: 'Resultado 1', item: { id: 1 } }, { label: 'Resultado 2', item: { id: 2 } }];
  const layers = options.mode === 'number' ? ['letters'] : ['letters', 'symbols', 'accents'];
  for (const layer of layers) {
    m.layer = layer; m.shift = 0; m.focus = { zone: 'grid', row: 1, item: 0 }; m.desiredX = 2;
    const ids = [...m.grid().flat().map(k => k.id), ...m.layout().suggestions.map(k => k.id), ...m.layout().results.flat().map(k => k.id)];
    for (const id of ids) assert.ok(route(m, id), `${options.mode}/${layer}: a tecla ${id} é alcançável só com direções`);
    // De cada tecla da grade se chega a todas as outras (nada de beco sem saída).
    for (const from of m.grid().flat()) { m.moveTo(from.id); for (const to of ['a:done', 'a:backspace', m.grid()[0][0].id]) assert.ok(route(m, to), `${options.mode}/${layer}: de ${from.id} até ${to}`); }
  }
}
// Cada caractere do português está em alguma camada.
const every = new Set(); for (const layer of ['letters', 'symbols', 'accents']) { const m = model({ value: '' }); m.layer = layer; m.grid().flat().forEach(k => { if (k.type === 'char') every.add(k.value); }); }
for (const ch of 'abcdefghijklmnopqrstuvwxyzáàâãäéèêëíìîïóòôõöúùûüçñ0123456789.,:;!?-()@#$%&*+=/"\'') assert.ok(every.has(ch), 'falta a tecla ' + ch);

// Movimento: vertical preserva a coluna e para nas bordas; horizontal dá a volta só na grade.
const nav = model({ value: '', suggestions: ['uma', 'duas', 'três'] });
nav.moveTo('c:5'); nav.move(40); assert.equal(nav.focused().id, 'c:t', 'baixo desce na mesma coluna (5 → t)'); nav.move(40); assert.equal(nav.focused().id, 'c:g'); nav.move(38); assert.equal(nav.focused().id, 'c:t', 'sobe e volta na mesma coluna');
nav.moveTo('c:z'); nav.move(37); assert.equal(nav.focused().id, 'c:-', 'nas laterais da grade o foco dá a volta'); nav.move(39); assert.equal(nav.focused().id, 'c:z');
nav.moveTo('c:p'); nav.move(40); nav.move(40); nav.move(40); nav.move(40); nav.move(40); assert.equal(nav.focused().zone, 'grid'); assert.equal(nav.focus.row, 4, 'embaixo o foco para na última linha');
nav.moveTo('c:1'); for (let i = 0; i < 6; i++) nav.move(38); assert.equal(nav.focused().zone, 'sugg', 'acima da grade ficam as sugestões'); nav.move(38); assert.equal(nav.focused().zone, 'sugg', 'no topo o foco para');
nav.move(37); assert.equal(nav.focused().id, 's:0'); nav.move(37); assert.equal(nav.focused().id, 's:0', 'as sugestões não dão a volta');
nav.move(39); nav.move(39); nav.move(39); assert.equal(nav.focused().id, 's:2');
// Coluna se mantém ao atravessar uma linha estreita (ex.: 5 → 8 → 5 nas teclas largas da última linha).
const wide = model({ value: '' }); wide.moveTo('c:n'); wide.move(40); const mid = wide.focused().id; assert.equal(mid, 'a:space', 'baixo de n cai em Espaço'); wide.move(38); assert.equal(wide.focused().id, 'c:n', 'e sobe de volta para n');
// Número 3x4.
const keypad = model({ mode: 'number', value: '' }); same(keypad.grid().map(r => r.length), [3, 3, 3, 1, 2], 'teclado numérico em 3 colunas');
assert.equal(model({ mode: 'number', value: '', allowNegative: true, decimal: true }).grid()[3].length, 3);

// ---- Janela: cenário de aceite, só com direções, confirmar e voltar ------------------------------------------------------
const field = button(document, 'gameName'); field.focus(); // item de origem
function active() { const k = KB.active; assert.ok(k, 'teclado aberto'); return k.model; }
function steer(id) { const m = active(); const way = route(m, id); assert.ok(way, 'sem caminho até ' + id); way.forEach(k => key(k)); is(m.focused().id, id); }
function type(id) { steer(id); key(13); }
function typeText(text) { for (const ch of text) { const lower = ch.toLowerCase(); if (ch !== lower) { steer('a:shift'); key(13); } type(KB.createModel({}).grid().flat().some(k => k.id === 'c:' + lower) ? 'c:' + lower : null); } }
const open = (options, element = field) => { element.focus(); const promise = KB.open({ origin: element, ...options }); const box = { done: false, value: undefined }; promise.then(v => { box.done = true; box.value = v; }); return box; };

// Renomear para "Pokémon: Edição Coração", errar uma letra no meio e corrigir, sem nenhum atalho de botão.
let box = open({ title: 'Nome na biblioteca', value: 'Pokemon', mode: 'text', maxLength: 120, suggestions: ['Pokemon Original'] });
assert.equal(ui.depth(), 1); assert.equal(active().value, 'Pokemon');
for (let i = 0; i < 7; i++) { steer('a:backspace'); key(13); } assert.equal(active().value, '', 'Apagar limpa o campo');
function typeChars(text) {
  const accents = new Set('áàâãäéèêëíìîïóòôõöúùûüñ'); const symbols = new Set(':;!?');
  for (const ch of text) {
    const lower = ch.toLowerCase(), upperCase = ch !== lower;
    if (upperCase) { steer('a:shift'); key(13); }
    if (accents.has(lower)) { steer('a:accents'); key(13); } else if (symbols.has(ch)) { steer('a:symbols'); key(13); }
    if (ch === ' ') { steer('a:space'); key(13); continue; }
    type('c:' + (upperCase ? lower : ch));
    if (symbols.has(ch)) { steer('a:symbols'); key(13); } // volta às letras
  }
}
typeChars('Pokémon: Edição Coraçao');
assert.equal(active().value, 'Pokémon: Edição Coraçao', 'digitou com a letra errada no meio (falta o til)');
// Corrige a letra: cursor uma casa para trás pela tecla ◀, apaga a errada e põe a certa. Nada de atalho de botão.
steer('a:left'); key(13); steer('a:backspace'); key(13);
assert.equal(active().value, 'Pokémon: Edição Coraço', 'a letra errada saiu do meio do texto');
assert.equal(active().value.slice(active().cursor), 'o', 'o cursor ficou no meio, antes do "o" final');
typeChars('ã'); assert.equal(active().value, 'Pokémon: Edição Coração');
steer('a:done'); key(13); await flush();
assert.ok(box.done && box.value === 'Pokémon: Edição Coração', 'concluir devolve o texto corrigido');
assert.equal(ui.depth(), 0); is(document.activeElement, field, 'o foco volta ao item de origem');

// Texto final exato do aceite.
box = open({ title: 'Nome', value: '', mode: 'text' }); typeChars('Pokémon: Edição Cora'); typeChars('çã'); typeChars('o'); assert.equal(active().value, 'Pokémon: Edição Coração');
steer('a:done'); key(13); await flush(); assert.equal(box.value, 'Pokémon: Edição Coração', 'Pokémon: Edição Coração só com direções, confirmar e voltar');

// Cancelar mantém o nome: sem mudança fecha direto; com mudança pergunta, e voltar na pergunta mantém a edição.
box = open({ value: 'Nome antigo', mode: 'text' });
key(10009); await flush(); assert.ok(box.done && box.value === null, 'sem alterações, voltar fecha sem perguntar'); assert.equal(ui.depth(), 0); is(document.activeElement, field);
box = open({ value: 'Nome antigo', mode: 'text' }); type('c:x');
key(10009); await flush(); assert.equal(ui.depth(), 2, 'texto alterado: pede confirmação antes de descartar'); assert.ok(!box.done);
assert.ok(document.body.querySelector('.ui-confirm'), 'a confirmação aparece sobre o teclado');
key(13); await flush(); assert.equal(ui.depth(), 1, 'o foco da confirmação começa em "Continuar editando"'); assert.equal(active().value, 'Nome antigox', 'a edição continua');
key(10009); await flush(); key(10009); await flush(); assert.equal(ui.depth(), 1, 'voltar na confirmação também mantém a edição');
key(10009); await flush(); key(39); key(13); await flush(); assert.ok(box.done && box.value === null, 'descartar fecha e devolve null'); assert.equal(ui.depth(), 0); is(document.activeElement, field, 'o foco volta ao campo');

// ---- Botões do controle: atalhos, repetição, botão superior e foco exclusivo ----------------------------------------------
box = open({ value: 'abc', mode: 'text', maxLength: 10 });
key(1001); assert.equal(active().value, 'abc ', 'o botão superior vira espaço (antes do volume)');
assert.equal(key(1001).handled, true, 'o teclado consome o botão superior');
for (let i = 0; i < 3; i++) key(1002, { repeat: i > 0 }); assert.equal(active().value, 'ab', 'apagar repete ao segurar (quadrado/X)');
key(1003); assert.equal(active().cursor, 1, 'L1 move o cursor'); key(1003, { repeat: true }); assert.equal(active().cursor, 0, 'L1 repete ao segurar'); key(1003, { repeat: true }); assert.equal(active().cursor, 0, 'no começo o cursor para');
key(1004); assert.equal(active().cursor, 1, 'R1 move o cursor');
key(1005); assert.equal(active().shift, 1); key(1005, { repeat: true }); assert.equal(active().shift, 1, 'maiúsculas não repetem'); key(1005); assert.equal(active().shift, 2); key(1005); assert.equal(active().shift, 0);
key(1006); assert.equal(active().layer, 'symbols', 'R2 abre os símbolos'); key(1006); assert.equal(active().layer, 'letters');
assert.equal(key(13, { repeat: true }).handled, true); assert.equal(active().value, 'ab', 'confirmar repetido não digita');
key(1007, { repeat: true }); await flush(); assert.ok(!box.done, 'concluir repetido não conclui'); key(1007); await flush(); assert.ok(box.done && box.value === 'ab', 'Menu conclui o texto');
// Toda tecla é engolida: nenhum botão vaza para a tela de baixo.
box = open({ value: '', mode: 'text' }); for (const k of [37, 38, 39, 40, 13, 1002, 1003, 1004, 1005, 1006]) assert.equal(key(k).handled, true, 'botão ' + k); key(10009); await flush();
// Limite: tecla que não cabe avisa e não digita.
box = open({ value: 'abcd', mode: 'text', maxLength: 4 }); const before = sounds.length; type('c:e'); assert.equal(active().value, 'abcd'); assert.ok(/Limite de 4/.test(active().error)); assert.ok(sounds.length > before, 'o limite faz soar o aviso');
assert.ok(KB.active.root.querySelector('.kb-count').textContent === '4 / 4', 'o limite fica visível'); key(1007); await flush();

// Rodapé: todo atalho tem botão e símbolo do controle.
box = open({ value: '', mode: 'text' }); const foot = KB.active.root.querySelector('.ui-footer');
same(foot.querySelectorAll('[data-pad]').map(n => n.getAttribute('data-pad')), ['confirm', 'action1', 'top', 'l1', 'r1', 'l2', 'r2', 'menu', 'back']);
foot.querySelectorAll('button')[2].click(); assert.equal(active().value, ' ', 'o botão do rodapé faz o mesmo que o do controle');
foot.querySelectorAll('button')[1].click(); assert.equal(active().value, '', 'apagar pelo rodapé'); key(10009); await flush();

// ---- Teclado físico ------------------------------------------------------------------------------------------------
const phys = (k, props = {}) => key(k, { controller: false, key: props.key, ...props });
box = open({ value: '', mode: 'text', maxLength: 20 });
['P', 'o', 'k', 'é', 'm', 'o', 'n'].forEach(c => phys(c.toUpperCase().charCodeAt(0), { key: c })); assert.equal(active().value, 'Pokémon', 'o texto digitado entra direto');
phys(32, { key: ' ' }); phys(8, { key: 'Backspace' }); assert.equal(active().value, 'Pokémon');
phys(37, { key: 'ArrowLeft', ctrlKey: true }); phys(36, { key: 'Home' }); assert.equal(active().cursor, 0); phys(46, { key: 'Delete' }); assert.equal(active().value, 'okémon', 'Delete apaga à frente');
phys(35, { key: 'End' }); assert.equal(active().cursor, 6);
phys(65, { key: 'ç', ctrlKey: true, altKey: true }); assert.ok(active().value.endsWith('ç'), 'AltGr (Ctrl+Alt) digita o caractere');
const length = active().value.length; phys(229, { key: 'Process' }); phys(65, { key: 'Dead' }); phys(65, { key: 'a', isComposing: true }); assert.equal(active().value.length, length, 'tecla morta e composição de IME não digitam');
phys(65, { key: 'a', ctrlKey: true }); assert.equal(active().value.length, length, 'Ctrl+letra não digita');
phys(112, { key: 'F1' }); phys(9, { key: 'Tab' }); assert.equal(active().value.length, length, 'teclas de função não digitam');
// Setas físicas movem as teclas virtuais (como as do controle); Enter conclui; Esc volta.
const first = active().focused().id; phys(39, { key: 'ArrowRight' }); assert.notEqual(active().focused().id, first);
const pasteHandlers = document.listeners.paste || []; assert.ok(pasteHandlers.length >= 1, 'o teclado escuta a colagem (Ctrl+V)');
let prevented = false; pasteHandlers.forEach(h => h({ clipboardData: { getData: () => 'Colado!' }, preventDefault() { prevented = true; } })); assert.ok(prevented); assert.ok(active().value.includes('Colado!'), 'Ctrl+V cola no cursor');
const big = active().value.length; pasteHandlers.forEach(h => h({ clipboardData: { getData: () => 'x'.repeat(100) }, preventDefault() { } })); assert.equal(active().value.length, 20, 'colar também respeita o limite (' + big + ' → 20)');
phys(13, { key: 'Enter' }); await flush(); assert.ok(box.done && typeof box.value === 'string' && box.value.length === 20, 'Enter físico conclui');
assert.equal((document.listeners.paste || []).length, 0, 'ao fechar, a escuta de colagem é removida');
box = open({ value: 'x', mode: 'text' }); phys(27, { key: 'Escape' }); await flush(); assert.ok(box.done && box.value === null, 'Esc fecha sem mudanças');
box = open({ value: '', mode: 'multiline' }); phys(97, { key: 'a' }); phys(13, { key: 'Enter' }); phys(98, { key: 'b' }); assert.equal(active().value, 'a\nb', 'Enter no multilinha quebra a linha'); phys(13, { key: 'Enter', ctrlKey: true }); await flush(); assert.equal(box.value, 'a\nb');
assert.equal(document.listeners.paste.length, 0);

// ---- Multilinha, número e validação --------------------------------------------------------------------------------------
box = open({ value: '', mode: 'multiline', maxLength: 50 }); assert.ok(KB.active.model.grid().flat().some(k => k.id === 'a:newline'), 'multilinha tem Nova linha'); type('c:a'); type('a:newline'); type('c:b'); assert.equal(active().value, 'a\nb'); key(1007); await flush(); assert.equal(box.value, 'a\nb');
box = open({ value: '', mode: 'number', min: 1, max: 10, allowNegative: false }); type('c:5'); type('c:0'); steer('a:done'); key(13); await flush();
assert.ok(!box.done, 'valor fora do limite não conclui'); assert.match(KB.active.root.querySelector('.kb-error').textContent, /máximo/); type('a:backspace'); steer('a:done'); key(13); await flush(); assert.equal(box.value, '5');
box = open({ value: 'x', mode: 'text', validate: v => (v.length < 3 ? 'Mínimo de 3 letras.' : '') }); key(1007); await flush(); assert.ok(!box.done); assert.equal(KB.active.root.querySelector('.kb-error').textContent, 'Mínimo de 3 letras.'); key(10009); await flush(); key(39); key(13); await flush(); assert.ok(box.done);

// ---- Sugestões ------------------------------------------------------------------------------------------------------
box = open({ value: 'pokemon.exe', mode: 'text', suggestions: ['Pokémon Legends', 'pokemon.exe'] });
same(KB.active.model.layout().suggestions.map(s => s.label), ['Pokémon Legends'], 'a sugestão igual ao texto não aparece');
steer('s:0'); key(13); assert.equal(active().value, 'Pokémon Legends', 'escolher a sugestão preenche o campo'); key(1007); await flush(); assert.equal(box.value, 'Pokémon Legends');

// ---- Busca: resultados no teclado, atraso de 450 ms e resposta atrasada descartada ----------------------------------------------
const calls = []; const pending = [];
function search(query) { calls.push(query); return new Promise(resolve => pending.push({ query, resolve })); }
const picks = []; box = open({ value: '', mode: 'search', search, onPick: (item, text) => picks.push([item.id, text]), maxLength: 30 });
type('c:p'); tick(449); assert.equal(calls.length, 0, 'não busca antes de ~450 ms sem digitar'); assert.equal(active().state, '', 'uma letra só ainda não busca');
type('c:o'); tick(449); assert.equal(calls.length, 0, 'digitar de novo reinicia a espera'); tick(2); same(calls, ['po']); assert.equal(active().state, 'Buscando…');
type('c:k'); tick(500); same(calls, ['po', 'pok']);
// A resposta mais nova chega primeiro; a antiga chega depois e é descartada.
pending[1].resolve([{ id: 7, name: 'Pokémon Legends: Z-A' }, { id: 8, name: 'Pokémon Violet' }]); await flush();
same(active().results.map(r => r.label), ['Pokémon Legends: Z-A', 'Pokémon Violet']);
pending[0].resolve([{ id: 1, name: 'Resultado velho' }]); await flush();
same(active().results.map(r => r.label), ['Pokémon Legends: Z-A', 'Pokémon Violet'], 'resposta atrasada não substitui a busca mais recente');
assert.equal(KB.active.root.querySelectorAll('.kb-result').length, 2, 'os resultados aparecem acima do teclado');
// Escolhe a ficha só com direções e confirmar.
steer('r:1'); key(13); await flush();
same(picks, [[8, 'pok']], 'escolher o resultado entrega a ficha e o texto digitado'); assert.ok(box.done); assert.equal(ui.depth(), 0); is(document.activeElement, field);
// Erro e vazio viram aviso na tela, sem travar.
box = open({ value: '', mode: 'search', search: () => Promise.reject(new Error('Sem conexão com o catálogo.')) }); type('c:a'); type('c:b'); tick(500); await flush(); assert.equal(active().state, 'Sem conexão com o catálogo.'); assert.equal(active().results.length, 0);
box = open({ value: '', mode: 'search', search: () => Promise.resolve([]) }) ; // já há outro aberto: ignorado
assert.ok(box && !box.done, 'uma só janela por vez'); key(1007); await flush();
box = open({ value: '', mode: 'search', search: () => Promise.resolve([]) }); type('c:a'); type('c:b'); tick(500); await flush(); assert.match(active().state, /Nenhum resultado/); key(1007); await flush();
// Textos próprios da busca (a Central usa para a lista de jogos); sem eles, valem os da ficha.
box = open({ value: '', mode: 'search', search: () => Promise.resolve([{ id: 1, name: 'Alpha' }]), resultsNote: 'Escolha um jogo para abrir.' }); type('c:a'); type('c:b'); tick(500); await flush(); assert.equal(active().state, 'Escolha um jogo para abrir.'); key(1007); await flush();
box = open({ value: '', mode: 'search', search: () => Promise.resolve([]), emptyNote: 'Nenhum jogo com esse nome.' }); type('c:a'); type('c:b'); tick(500); await flush(); assert.equal(active().state, 'Nenhum jogo com esse nome.'); key(1007); await flush();
// Resposta que chega depois de fechar não faz nada.
const late = []; box = open({ value: '', mode: 'search', search: q => new Promise(r => late.push(r)) }); type('c:a'); type('c:b'); tick(500); key(10009); await flush(); key(39); key(13); await flush();
assert.ok(box.done); late[0]([{ id: 1, name: 'x' }]); await flush(); assert.equal(ui.depth(), 0, 'busca atrasada depois de fechar é ignorada');

// ---- Confirmação convive com o teclado: o botão superior ainda é espaço no teclado, não na confirmação ----------------------------------
box = open({ value: 'a', mode: 'text' }); key(1002); type('c:b'); key(10009); await flush(); assert.equal(key(1001).handled, false, 'sobre a confirmação o botão superior volta a ser o volume'); key(10009); await flush(); key(10009); await flush();

console.log('PASS: teclado virtual: acentos, cursor com emoji, limite, cancelamento, movimento, busca com resposta atrasada, número, físico e só com direções.');
