import assert from 'node:assert/strict';
import { loadUi, button } from './helpers/fake-dom.mjs';

const { ui, document, key } = loadUi(['tv/ui-stack.js']);
const is = (a, b, message) => assert.ok(a === b, message || 'elemento inesperado com o foco');
const origin = button(document, 'origin'), other = button(document, 'other');
origin.focus();

// Sem camada, nada é tratado: as telas antigas seguem como estão.
assert.equal(ui.depth(), 0);
assert.equal(key(40).handled, false, 'sem camada o botão passa para a tela antiga');

// A camada do topo recebe primeiro e engole o resto (foco exclusivo).
const seen = [], root = document.createElement('div'); document.body.appendChild(root); root.hidden = true;
const first = ui.push({ root, onKey: e => { seen.push(e.keyCode); return e.keyCode === 40; } });
assert.equal(root.hidden, false, 'push mostra a camada');
assert.equal(key(40).handled, true); assert.equal(key(13).handled, true, 'botão não tratado também é engolido');
assert.deepEqual(seen, [40, 13]);
const swallowed = key(1002); assert.equal(swallowed.handled, true); assert.equal(swallowed.prevented, true, 'botão engolido não chega ao navegador');

// Camadas empilham: só a de cima recebe; voltar fecha uma por vez e devolve o foco ao item de origem.
other.focus();
const rootTwo = document.createElement('div'); document.body.appendChild(rootTwo);
const seenTwo = []; const second = ui.push({ root: rootTwo, onKey: e => { seenTwo.push(e.keyCode); return false; } });
assert.equal(ui.depth(), 2); seen.length = 0; key(38);
assert.deepEqual(seen, [], 'camada de baixo não recebe nada'); assert.deepEqual(seenTwo, [38]);
key(10009); assert.equal(ui.depth(), 1, 'voltar fecha só o topo'); assert.equal(rootTwo.hidden, true);
is(document.activeElement, other, 'o foco volta ao item que abriu a camada');
key(10009); assert.equal(ui.depth(), 0); assert.equal(root.hidden, true); is(document.activeElement, origin, 'o foco volta à origem da primeira camada');
// hideOnClose: false mantém o root visível ao fechar (a opção passa pelo push; antes era ignorada).
const keep = document.createElement('div'); document.body.appendChild(keep); const kept = ui.push({ root: keep, hideOnClose: false }); kept.close(); assert.equal(keep.hidden, false, 'hideOnClose: false não esconde o root ao fechar');
const hide = document.createElement('div'); document.body.appendChild(hide); ui.push({ root: hide }).close(); assert.equal(hide.hidden, true, 'sem a opção, o root é escondido ao fechar');

// Voltar nunca repete; onBack pode recusar (ex.: texto alterado).
origin.focus(); let asked = 0, allow = false;
const guarded = ui.push({ root, onBack: () => { asked++; return allow; } });
key(10009, { repeat: true }); assert.equal(asked, 0, 'repetição de voltar é ignorada'); assert.equal(ui.depth(), 1);
key(10009); assert.equal(asked, 1); assert.equal(ui.depth(), 1, 'onBack devolveu false: a camada fica');
allow = true; key(10009); assert.equal(ui.depth(), 0); is(document.activeElement, origin, '');
key(10009 + 0, { key: 'Escape', keyCode: 27 }); // sem camada: ignorado

// Botão superior (volume): passa para o volume, a menos que a camada o queira (teclado).
const plain = ui.push({ root }); assert.equal(key(1001).handled, false, 'volume rápido continua valendo sob uma camada comum'); plain.close();
let spaces = 0; const typing = ui.push({ root, volumeKey: true, onKey: e => { if (e.keyCode === 1001) spaces++; return true; } });
assert.equal(key(1001).handled, true); assert.equal(spaces, 1, 'o teclado fica com o botão superior antes do volume'); typing.close();

// Origem sumiu: usa o plano B.
const gone = button(document, 'gone'); gone.focus(); const fallbackTarget = button(document, 'fallback');
const orphan = ui.push({ root, fallback: () => fallbackTarget }); gone.remove(); orphan.close();
is(document.activeElement, fallbackTarget, 'sem o item de origem, o foco vai ao plano B');

// Fechar uma camada de baixo fecha as de cima e avisa cada uma.
const closed = []; const a = ui.push({ onClose: () => closed.push('a') }), b = ui.push({ onClose: () => closed.push('b') });
a.close(); assert.deepEqual(closed, ['b', 'a']); assert.equal(ui.depth(), 0); assert.equal(a.close(), false, 'fechar duas vezes não faz nada');

// Rolagem: item abaixo ou acima da área visível move o contêiner com folga.
const box = document.createElement('div'); box.rect = { top: 100, bottom: 400 }; const item = document.createElement('button');
item.rect = { top: 380, bottom: 440 }; ui.scrollInto(item, box); assert.equal(box.scrollTop, 440 - 400 + 18);
item.rect = { top: 60, bottom: 120 }; const before = box.scrollTop; ui.scrollInto(item, box); assert.equal(box.scrollTop, before - (100 + 18 - 60));
item.rect = { top: 150, bottom: 200 }; const stable = box.scrollTop; ui.scrollInto(item, box); assert.equal(box.scrollTop, stable, 'item já visível não rola');

// Movimento padrão por posição: direções param nas bordas e confirmar clica.
const grid = document.createElement('div'); document.body.appendChild(grid);
const cells = [[0, 0], [200, 0], [0, 100], [200, 100]].map(([x, y], i) => { const c = document.createElement('button'); c.id = 'cell' + i; c.rect = { left: x, right: x + 100, top: y, bottom: y + 50 }; grid.appendChild(c); return c; });
const simple = ui.push({ root: grid });
cells[0].focus(); key(39); is(document.activeElement, cells[1], ''); key(40); is(document.activeElement, cells[3], '');
key(39); is(document.activeElement, cells[3], 'na borda o foco para'); key(37); key(38); is(document.activeElement, cells[0], '');
key(13); assert.equal(cells[0].clicks, 1); key(13, { repeat: true }); assert.equal(cells[0].clicks, 1, 'confirmar não repete'); simple.close();

console.log('PASS: pilha de telas com foco exclusivo, retorno do foco, voltar sem repetição, volume, plano B e rolagem.');
