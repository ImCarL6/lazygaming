// Primeiro uso: se outra tela salvou as pastas antes (409 stale-revision), a tela relê a biblioteca em vez de repetir a revisão velha.
// Sem isso o botão "Adicionar pasta" falhava para sempre com o mesmo erro até o primeiro uso ser reaberto.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const elements = new Map();
function stub(id) {
  if (!elements.has(id)) {
    const target = { id, hidden: id === 'firstRun', children: [], dataset: {}, style: {}, textContent: '', value: '', disabled: false, className: '', offsetWidth: 0, length: 0,
      classList: { add() {}, remove() {}, toggle() {}, contains() { return false; } }, querySelector: () => stub(id + '>q'), querySelectorAll: () => [],
      append(...nodes) { this.children.push(...nodes); }, appendChild(n) { this.children.push(n); return n; }, removeChild() { this.children.pop(); }, lastChild: null, firstChild: null, setAttribute() {}, getAttribute: () => null, focus() {}, addEventListener() {} };
    elements.set(id, new Proxy(target, { get: (t, p) => (p in t ? t[p] : (() => stub(id + '.' + String(p)))), set: (t, p, v) => { t[p] = v; return true; } }));
  }
  return elements.get(id);
}

const library = { preferences: { folders: [{ path: 'C:\\Jogos', enabled: true }], steam: true, automatic: true, intervalMinutes: 5, revision: 1 }, folders: [{ path: 'C:\\Jogos', available: true }], games: [] };
const server = { revision: 1, saved: [] };
const snapshot = () => JSON.parse(JSON.stringify({ ...library, preferences: { ...library.preferences, revision: server.revision } }));
const calls = [];
async function api(path, payload) {
  calls.push({ path, payload });
  if (path === '/api/hub/setup') return { preferences: { setupCompleted: false, controllerSource: 'auto' }, screens: [], audio: [], displayPath: 'tela-1', controller: { connected: false }, controllerOptions: {} };
  if (path === '/api/hub') return snapshot();
  if (path === '/api/hub/integration') return { blockSteamGuide: true };
  if (path === '/api/hub/settings') {
    if (payload.revision !== server.revision) throw Object.assign(Error('A configuração mudou desde que esta tela foi aberta. Nada foi alterado.'), { code: 'stale-revision', status: 409 });
    server.revision++; library.preferences = { ...payload, revision: server.revision }; server.saved.push(payload.folders.map(f => f.path)); return snapshot();
  }
  return {};
}

const context = { document: { getElementById: stub, querySelector: () => stub('doc>q'), querySelectorAll: () => [], createElement: tag => stub('new-' + tag + '-' + elements.size) },
  $: stub, api, focusControl() {}, playMenuSound() {}, playLauncherOpen() {}, renderPadGlyphs() {}, SPControllerArt: { family: () => 'xbox', render() {} },
  pickPath: async () => 'D:\\Novos', setInterval: () => 1, clearInterval() {}, setTimeout: () => 1, clearTimeout() {}, console };
context.window = context;
vm.createContext(context);
vm.runInContext(readFileSync('tv/first-run.js', 'utf8'), context);
const settle = async () => { for (let i = 0; i < 20; i++) await new Promise(r => setImmediate(r)); };

context.window.SPFirstRun.start(true);
await settle();
for (let i = 0; i < 3; i++) { stub('frNext').onclick(); await settle(); }   // telas -> controle -> áudio -> pastas (carrega a biblioteca)
assert.ok(calls.some(c => c.path === '/api/hub'), 'a etapa das pastas carregou a biblioteca');

// Outra tela (a Central do app) salvou as pastas depois que o primeiro uso leu a biblioteca.
server.revision = 2; library.preferences = { ...library.preferences, folders: [{ path: 'C:\\Jogos', enabled: true }, { path: 'E:\\Outra', enabled: true }] };
stub('frAddFolder').onclick(); await settle();
assert.equal(server.saved.length, 0, 'a primeira tentativa foi recusada (revisão velha)');
assert.ok(stub('frError').textContent.includes('mudou'), 'o motivo aparece');
const reloads = calls.filter(c => c.path === '/api/hub').length;
assert.ok(reloads >= 2, 'depois do 409 a biblioteca é relida (era isso que faltava)');

// A segunda tentativa já parte da revisão e das pastas novas, e grava sem apagar a pasta da outra tela.
stub('frAddFolder').onclick(); await settle();
assert.equal(server.saved.length, 1, 'a segunda tentativa grava');
assert.deepEqual(server.saved[0], ['C:\\Jogos', 'E:\\Outra', 'D:\\Novos'], 'com as pastas da outra tela preservadas');
assert.equal(calls.filter(c => c.path === '/api/hub/settings').pop().payload.revision, 2, 'e com a revisão nova');

console.log('PASS: o primeiro uso relê a biblioteca ao receber stale-revision e a próxima tentativa grava com a revisão e as pastas novas.');
