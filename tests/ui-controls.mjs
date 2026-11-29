import assert from 'node:assert/strict';
import { loadUi, button } from './helpers/fake-dom.mjs';

const { ui, document, key, flush } = loadUi();
const is = (a, b, message) => assert.ok(a === b, message || 'elemento inesperado');
const ev = (keyCode, props = {}) => ({ keyCode, controller: true, repeat: false, preventDefault() { }, ...props });

// ---- Lista: posição por item, bordas, desativados, páginas ---------------------------------------------------------
const picked = [];
const list = ui.list({ onPick: item => picked.push(item.id), pageSize: 3 });
document.body.appendChild(list.el);
const rows = n => Array.from({ length: n }, (_, i) => ({ id: 'i' + i, label: 'Item ' + i, disabled: false }));
list.setItems(rows(8)); list.focus();
assert.equal(list.selected().id, 'i0'); assert.ok(document.activeElement.classList.contains('selected'), 'o foco está no item escolhido');
list.handleKey(ev(40)); list.handleKey(ev(40)); assert.equal(list.selected().id, 'i2');
list.handleKey(ev(38)); list.handleKey(ev(38)); list.handleKey(ev(38)); assert.equal(list.selected().id, 'i0', 'no topo o foco para, sem dar a volta');
list.handleKey(ev(1004)); assert.equal(list.selected().id, 'i3', 'R1 pula uma página'); list.handleKey(ev(1003)); assert.equal(list.selected().id, 'i0');
list.handleKey(ev(1006)); assert.equal(list.selected().id, 'i7', 'R2 vai ao fim'); list.handleKey(ev(40)); assert.equal(list.selected().id, 'i7', 'no fim o foco para');
list.handleKey(ev(1005)); assert.equal(list.selected().id, 'i0', 'L2 vai ao início');
assert.equal(list.handleKey(ev(37)), false, 'esquerda não é da lista');
list.handleKey(ev(13)); assert.deepEqual(picked, ['i0']); list.handleKey(ev(13, { repeat: true })); assert.deepEqual(picked, ['i0'], 'confirmar não repete');
// Dados mudam: o foco continua no mesmo item, não no mesmo índice.
list.select('i5', true); list.setItems([{ id: 'novo', label: 'Novo' }, ...rows(8)]); assert.equal(list.selected().id, 'i5', 'posição por id, mesmo com item novo antes');
list.setItems(rows(8).filter(r => r.id !== 'i5')); assert.equal(list.selected().id, 'i6', 'item sumiu: vai ao vizinho mais próximo');
list.setItems(rows(3)); assert.equal(list.selected().id, 'i2', 'lista encolheu: vai ao último');
// Desativados são pulados.
list.setItems([{ id: 'a', label: 'A' }, { id: 'b', label: 'B', disabled: true }, { id: 'c', label: 'C' }]); list.select('a', true);
list.handleKey(ev(40)); assert.equal(list.selected().id, 'c'); list.handleKey(ev(38)); assert.equal(list.selected().id, 'a');
// Clique do mouse escolhe e confirma.
list.el.querySelectorAll('button')[2].click(); assert.equal(picked.at(-1), 'c');
// Rolagem acompanha o foco.
const scrollList = ui.list({}); document.body.appendChild(scrollList.el); scrollList.el.rect = { top: 0, bottom: 200 };
function layout() { scrollList.el.querySelectorAll('button').forEach((b, n) => { b.rect = { top: n * 60 - scrollList.el.scrollTop, bottom: n * 60 + 50 - scrollList.el.scrollTop }; }); }
scrollList.setItems(rows(6)); layout(); scrollList.focus();
for (let i = 0; i < 5; i++) { scrollList.handleKey(ev(40)); layout(); }
assert.ok(scrollList.el.scrollTop > 0, 'a lista rola quando o foco passa da área visível'); assert.ok(scrollList.el.hasAttribute('data-scroll'));

// ---- Liga/desliga --------------------------------------------------------------------------------------------------
const changes = []; const sw = ui.toggle({ label: 'Mouse', value: false, onChange: v => changes.push(v) });
assert.equal(sw.el.getAttribute('aria-checked'), 'false'); assert.equal(sw.el.getAttribute('role'), 'switch');
sw.handleKey(ev(13)); assert.deepEqual(changes, [true]); assert.equal(sw.el.getAttribute('aria-checked'), 'true');
sw.handleKey(ev(13, { repeat: true })); assert.deepEqual(changes, [true], 'confirmar segurado não alterna de novo');
sw.handleKey(ev(37)); assert.deepEqual(changes, [true, false], 'esquerda desliga'); sw.handleKey(ev(37)); assert.equal(changes.length, 2, 'já desligado: nada muda');
sw.handleKey(ev(39)); assert.equal(sw.get(), true); sw.el.click(); assert.equal(sw.get(), false, 'o clique faz o mesmo que confirmar');
assert.equal(sw.handleKey(ev(38)), false, 'cima/baixo ficam para quem move o foco');
const before = changes.length; sw.set(true, true); assert.equal(changes.length, before, 'mudança silenciosa não avisa'); assert.equal(sw.get(), true);

// ---- Ajuste numérico -----------------------------------------------------------------------------------------------
const values = []; const level = ui.stepper({ label: 'Sensibilidade', min: 0, max: 1, step: 0.1, value: 0.5, format: v => Math.round(v * 100) + '%', onChange: v => values.push(v) });
level.handleKey(ev(39)); level.handleKey(ev(39)); level.handleKey(ev(39)); assert.deepEqual(values, [0.6, 0.7, 0.8], 'passo decimal sem erro de ponto flutuante');
assert.ok(level.el.textContent.includes('80%'));
for (let i = 0; i < 10; i++) level.handleKey(ev(39));
assert.equal(level.get(), 1, 'trava no máximo');
const countAtMax = values.length; level.handleKey(ev(39)); assert.equal(values.length, countAtMax, 'no limite não dispara mudança');
level.handleKey(ev(1003)); assert.equal(level.get(), 0.5, 'L1 ajusta em passos grandes');
for (let i = 0; i < 20; i++) level.handleKey(ev(37));
assert.equal(level.get(), 0, 'trava no mínimo');
level.handleKey(ev(13)); assert.equal(level.get(), 0, 'confirmar não altera o valor');
level.el.onclick({ target: level.el.querySelector('[data-dir="1"]') }); assert.equal(level.get(), 0.1, 'o clique no ▶ aumenta');
level.el.onclick({ target: level.el.querySelector('[data-dir="-1"]') }); assert.equal(level.get(), 0);

// ---- Rodapé: símbolos do controle e botão para cada atalho -----------------------------------------------------------
let glyphCalls = 0; ui.configure({ glyphs: () => glyphCalls++ });
const used = []; const foot = ui.footer([{ pad: 'confirm', label: 'Escolher', onClick: () => used.push('confirm') }, { pad: 'back', label: 'Voltar', onClick: () => used.push('back') }, { pad: 'action1', label: 'Apagar', onClick: () => used.push('action1') }]);
const hints = foot.el.querySelectorAll('button'); assert.equal(hints.length, 3, 'um botão por atalho');
assert.deepEqual(hints.map(h => h.querySelector('[data-pad]').getAttribute('data-pad')), ['confirm', 'back', 'action1'], 'cada dica tem o espaço do símbolo do controle em uso');
hints.forEach(h => h.click()); assert.deepEqual(used, ['confirm', 'back', 'action1'], 'clicar faz o mesmo que o botão do controle'); assert.ok(glyphCalls >= 1, 'o rodapé pede os símbolos ao app');
foot.set([{ pad: 'menu', label: 'Concluir' }]); assert.equal(foot.el.querySelectorAll('button').length, 1);

// ---- Confirmação ---------------------------------------------------------------------------------------------------
const origin = button(document, 'origin'); origin.focus();
let answer; ui.confirm({ title: 'Descartar?', message: 'Perde o texto.', confirmLabel: 'Descartar', cancelLabel: 'Continuar', danger: true }).then(v => { answer = v; });
assert.equal(ui.depth(), 1); const dialog = document.body.querySelector('.ui-confirm'); assert.ok(dialog, 'a confirmação aparece');
assert.equal(dialog.querySelector('.ui-confirm-yes').classList.contains('danger'), true);
is(document.activeElement, dialog.querySelector('.ui-confirm-no'), 'o foco começa em cancelar, a ação segura');
key(13); await flush(); assert.equal(answer, false, 'confirmar no foco inicial cancela'); assert.equal(ui.depth(), 0); is(document.activeElement, origin, 'o foco volta ao item de origem');
assert.equal(document.body.querySelector('.ui-confirm'), null, 'a janela sai da tela');

answer = undefined; ui.confirm({ title: 'Descartar?', confirmLabel: 'Descartar' }).then(v => { answer = v; });
key(39); key(13); await flush(); assert.equal(answer, true, 'direita escolhe a confirmação e confirmar vale'); is(document.activeElement, origin);
answer = undefined; ui.confirm({ title: 'Descartar?' }).then(v => { answer = v; });
key(39); key(37); key(13); await flush(); assert.equal(answer, false, 'esquerda volta para cancelar');
answer = undefined; ui.confirm({ title: 'Descartar?' }).then(v => { answer = v; });
key(39); key(13, { repeat: true }); await flush(); assert.equal(answer, undefined, 'confirmar segurado não responde');
key(10009); await flush(); assert.equal(answer, false, 'bolinha cancela'); assert.equal(ui.depth(), 0);
answer = undefined; ui.confirm({ title: 'Apagar?', defaultConfirm: true }).then(v => { answer = v; });
is(document.activeElement, document.body.querySelector('.ui-confirm-yes'), 'foco inicial pode ser a confirmação quando pedido'); key(13); await flush(); assert.equal(answer, true);
// O botão superior (volume) passa por cima da confirmação; as outras teclas não vazam.
ui.confirm({ title: 'x' }); assert.equal(key(1001).handled, false); assert.equal(key(1002).handled, true); key(10009); await flush(); assert.equal(ui.depth(), 0);

console.log('PASS: lista, liga/desliga, ajuste, rodapé e confirmação: bordas, repetição, posição por item, cliques e retorno do foco.');
