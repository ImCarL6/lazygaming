// Avisos do plano do controle (2.6, X1 e X2): instalar o Tizen Studio pede a permissão do Windows (UAC) e criar o certificado Samsung pede
// o login numa página do navegador. Nenhum dos dois passa pelo controle e nós não os contornamos: o guia da TV avisa antes e oferece
// "Fazer depois". Sem sessão do app (nada para mostrar o aviso) a ação segue como antes. A senha nunca passa pelo teclado do app.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const elements = new Map();
function stub(id) {
  if (!elements.has(id)) {
    const target = { id, hidden: id === 'firstRun', children: [], dataset: {}, style: {}, textContent: '', value: '', disabled: false, className: '', offsetWidth: 0, length: 0,
      classList: { add() {}, remove() {}, toggle() {}, contains() { return false; } }, querySelector: () => stub(id + '>q'), querySelectorAll: () => [],
      append(...nodes) { this.children.push(...nodes); }, appendChild(n) { this.children.push(n); return n; }, removeChild() { this.children.pop(); }, lastChild: null, firstChild: null, setAttribute() {}, getAttribute: () => null };
    elements.set(id, new Proxy(target, { get: (t, p) => (p in t ? t[p] : (() => stub(id + '.' + String(p)))), set: (t, p, v) => { t[p] = v; return true; } }));
  }
  return elements.get(id);
}
const calls = [], asked = [];
let answer = false, loaded = true;
const context = { document: { getElementById: stub, querySelector: () => stub('doc>q'), querySelectorAll: () => [], createElement: tag => stub('new-' + tag + '-' + elements.size), activeElement: stub('origin') },
  $: stub, api: async (path, payload) => { calls.push({ path, payload }); return { status: { phase: 'tools-missing', steps: [] } }; },
  focusControl() {}, playMenuSound() {}, playLauncherOpen() {}, renderPadGlyphs() {}, SPControllerArt: { family: () => 'xbox', render() {} }, pickPath: async () => null,
  SPBrand: { name: 'Streemu Play' }, loadPcUi: async () => loaded, SPUi: { confirm: async options => { asked.push(options); return answer; } },
  setInterval: () => 1, clearInterval() {}, setTimeout: () => 1, clearTimeout() {}, console };
context.window = context;
vm.createContext(context);
vm.runInContext(readFileSync('tv/first-run.js', 'utf8'), context);
const settle = async () => { for (let i = 0; i < 20; i++) await new Promise(r => setImmediate(r)); };
const actions = () => calls.filter(c => c.path === '/api/hub/tv-install' && c.payload && c.payload.action).map(c => c.payload.action);

// X1: instalar o Tizen Studio
stub('frTvDownload').onclick(); await settle();
assert.equal(asked.length, 1, 'o aviso aparece antes de instalar');
assert.ok(/Windows/.test(asked[0].message) && /mouse ou teclado/.test(asked[0].message), 'o aviso diz que o Windows pede permissão e que vai precisar de mouse ou teclado');
assert.equal(asked[0].cancelLabel, 'Fazer depois', 'e deixa Fazer depois');
assert.deepEqual(actions(), [], 'Fazer depois não instala nada');
answer = true; stub('frTvDownload').onclick(); await settle();
assert.deepEqual(actions(), ['download-tools'], 'confirmado, segue o fluxo automático de sempre (sem contornar a permissão do Windows)');

// X2: login Samsung
calls.length = 0; asked.length = 0; answer = false;
stub('frTvSamsung').onclick(); await settle();
assert.equal(asked.length, 1); assert.ok(/conta Samsung/.test(asked[0].title) && /mouse ou teclado/.test(asked[0].message), 'o login Samsung avisa do navegador');
assert.ok(/senha nunca passa pelo Streemu Play/.test(asked[0].message), 'e que a senha não passa pelo app');
assert.equal(asked[0].cancelLabel, 'Fazer depois'); assert.deepEqual(actions(), [], 'Fazer depois não abre o login');
answer = true; stub('frTvSamsung').onclick(); await settle();
assert.deepEqual(actions(), ['samsung-certificate']);

// Sem a interface do controle carregada o fluxo não trava.
calls.length = 0; asked.length = 0; loaded = false;
stub('frTvDownload').onclick(); await settle();
assert.deepEqual(actions(), ['download-tools'], 'se o aviso não puder ser mostrado, a ação segue como antes');

// O texto de abertura do passo da TV já adianta o aviso, com a saída "Agora não".
const html = readFileSync('tv/index.html', 'utf8');
assert.ok(/id="frTvOffer"><h1[^>]*>Jogar pelo controle da TV\?<\/h1><p class="fr-note">[^<]*permissão do Windows[^<]*mouse ou teclado[^<]*Agora não/.test(html), 'a oferta da TV avisa de antemão');
console.log('PASS: instalar o Tizen Studio (UAC) e entrar na conta Samsung avisam que precisam de mouse ou teclado e oferecem Fazer depois, sem contornar nada.');
