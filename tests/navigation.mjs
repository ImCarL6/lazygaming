import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';

const source = readFileSync('tv/app.js', 'utf8');
const handler = source.slice(source.indexOf('function handleRemoteKey('), source.indexOf("document.addEventListener('keydown', handleRemoteKey)"));
const document = { activeElement: null };
const elements = {};
for (const id of ['settings', 'address', 'find', 'code', 'pair', 'reconnect', 'cancel', 'accept', 'closeOptions']) {
  elements[id] = { id, tagName: ['address', 'code'].includes(id) ? 'INPUT' : 'BUTTON', offsetParent: {}, disabled: false, clicks: 0,
    focus() { document.activeElement = this; }, blur() { document.activeElement = null; }, click() { this.clicks++; } };
}
elements.setup = { hidden: false }; elements.modal = { hidden: true }; elements.options = { hidden: true };
document.querySelectorAll = () => ['settings', 'address', 'find', 'code', 'pair', 'reconnect'].map(id => elements[id]);
for (const id of ['setup', 'modal', 'options']) elements[id].querySelectorAll = document.querySelectorAll;
const context = { desktop: false, setupParentOptions: false, controllerFocus: null, focusControl: e => e.focus(), lastNavigationAt: 0, document, $: id => elements[id], connected: true, focusSelectedGame: () => elements.settings.focus(), run: () => {}, refreshAudio: () => {} };
vm.createContext(context); vm.runInContext(handler, context);
function key(keyCode, repeat = false) {
  let prevented = false;
  context.handleRemoteKey({ keyCode, repeat, preventDefault() { prevented = true; } });
  return prevented;
}
for (const code of [65376, 65385, 13, 10009]) {
  elements.address.focus(); assert.equal(key(code), false, 'não interceptar edição do IME'); assert.equal(document.activeElement.id, 'find');
  elements.code.focus(); key(code); assert.equal(document.activeElement.id, 'pair');
  assert.equal(elements.setup.hidden, false, 'fechar teclado mantém conexão aberta');
}
elements.code.focus(); key(40); assert.equal(document.activeElement.id, 'code', 'setas continuam navegando no IME');
key(65376); assert.equal(document.activeElement.id, 'pair');
key(40); assert.equal(document.activeElement.id, 'reconnect', 'setas funcionam depois de Concluído');
key(38); assert.equal(document.activeElement.id, 'pair');
assert.equal(key(13), true); assert.equal(elements.pair.clicks, 1);
key(13, true); assert.equal(elements.pair.clicks, 1, 'OK mantido não repete comando');
key(10009); assert.equal(elements.setup.hidden, true);
key(10009); assert.equal(elements.options.hidden, true, 'bolinha em ação inferior volta à biblioteca');
document.activeElement = null; key(10009); assert.equal(elements.options.hidden, false); assert.equal(document.activeElement.id, 'closeOptions');
// ---- Botões novos do controle (1002 a 1007) e camadas da pilha -------------------------------------------------------------
{
  const layerSeen = []; let layerOpen = false, opened = 0, volumeToggles = 0;
  const desk = { ...context, desktop: true, SPUi: { depth: () => (layerOpen ? 1 : 0), handleKey: e => { layerSeen.push(e.keyCode); return true; } }, SPKeyboard: {}, playMenuSound() {},
    openKeyboardFor() { opened++; }, openVolume() { volumeToggles++; }, closeVolume() { volumeToggles++; }, volumeOpen: () => false };
  elements.setup.hidden = false; elements.options.hidden = true;
  const target = { id: 'gameName', tagName: 'INPUT', offsetParent: {}, disabled: false, clicks: 0, dataset: {}, getAttribute: n => (n === 'data-keyboard' ? 'text' : null), focus() { document.activeElement = this; }, blur() { document.activeElement = null; }, click() { this.clicks++; } };
  vm.createContext(desk); vm.runInContext(handler, desk);
  const press = (keyCode, props = {}) => { let prevented = false; desk.handleRemoteKey({ keyCode, repeat: false, preventDefault() { prevented = true; }, ...props }); return prevented; };
  // Sem camada, os botões novos não fazem nada nas telas antigas.
  elements.pair.focus(); desk.controllerFocus = elements.pair; const before = document.activeElement.id, setupBefore = elements.setup.hidden, pairClicks = elements.pair.clicks;
  for (const code of [1002, 1003, 1004, 1005, 1006, 1007]) { press(code, { controller: true }); assert.equal(document.activeElement.id, before, 'botão ' + code + ' não move o foco das telas antigas'); assert.equal(elements.pair.clicks, pairClicks); }
  assert.equal(elements.setup.hidden, setupBefore);
  // Com uma camada aberta, ela recebe tudo antes do volume e das telas antigas.
  layerOpen = true; for (const code of [1001, 1002, 1005, 13, 10009, 40]) press(code, { controller: true });
  assert.deepEqual(layerSeen, [1001, 1002, 1005, 13, 10009, 40], 'a camada do topo recebe o botão superior antes de handleVolumeKey');
  assert.equal(volumeToggles, 0, 'o volume não abre por baixo da camada'); assert.equal(elements.pair.clicks, pairClicks, 'confirmar não vaza para a tela de baixo'); assert.equal(elements.setup.hidden, false, 'voltar não fecha a tela de baixo');
  layerOpen = false;
  // Campo com data-keyboard: confirmar pelo controle abre o teclado virtual; o teclado físico mantém o IME de sempre.
  desk.controllerFocus = target; target.focus(); press(13, { controller: true }); assert.equal(opened, 1, 'confirmar no campo, pelo controle, abre o teclado virtual');
  press(13, { controller: true, repeat: true }); assert.equal(opened, 1, 'confirmar mantido não abre de novo');
  elements.saveGameName = { id: 'saveGameName', tagName: 'BUTTON', offsetParent: {}, disabled: false, clicks: 0, focus() { document.activeElement = this; }, click() { this.clicks++; } };
  press(13); assert.equal(opened, 1, 'Enter do teclado físico não abre o teclado virtual'); assert.equal(document.activeElement.id, 'saveGameName', 'o teclado físico segue o caminho de sempre: concluir e ir ao botão Salvar');
  target.focus(); desk.controllerFocus = target;
  desk.SPKeyboard = undefined; target.focus(); press(13, { controller: true }); assert.equal(opened, 1, 'sem o teclado carregado, o campo se comporta como antes');
  // Na TV (desktop falso) o campo nunca abre o teclado virtual.
  const tv = { ...desk, desktop: false, SPKeyboard: {} }; vm.createContext(tv); vm.runInContext(handler, tv); target.focus(); tv.controllerFocus = target;
  tv.handleRemoteKey({ keyCode: 13, controller: true, repeat: false, preventDefault() { } }); assert.equal(opened, 1, 'na TV o teclado da Samsung continua o único');
}
console.log('PASS: IME Concluído/Cancelar/Voltar/Enter libera os campos, mantém a tela e devolve foco aos botões; setas e OK único conferidos.');
