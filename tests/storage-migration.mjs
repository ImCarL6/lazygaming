// Migração das chaves de localStorage/sessionStorage da versão anterior para os nomes atuais (tv/storage-migration.js).
import assert from 'node:assert/strict';
import vm from 'node:vm';
import {readFileSync} from 'node:fs';
const read = f => readFileSync(f, 'utf8').replace(/^﻿/, '');
const source = read('tv/storage-migration.js');

class Store {
  constructor(initial = {}) { this.map = new Map(Object.entries(initial)); }
  getItem(k) { return this.map.has(k) ? this.map.get(k) : null; }
  setItem(k, v) { this.map.set(k, String(v)); }
  removeItem(k) { this.map.delete(k); }
  get size() { return this.map.size; }
}
// Carrega o script como a TV carrega: sem window (nada roda sozinho) ou com window (migra ao carregar).
function load(window) { const ctx = { window }; if (!window) delete ctx.window; vm.createContext(ctx); vm.runInContext(source + '\nthis.M = SPStorageMigration;', ctx); return ctx.M; }
const M = load(undefined);
// O resultado vem de outro contexto do vm: normaliza para comparar por estrutura.
const mig = (l, s) => JSON.parse(JSON.stringify(M.migrate(l, s)));
// Os nomes antigos vêm da própria tabela do script: este teste não repete literais do nome anterior.
const legacy = (k) => (M.local.find(p => p[1] === k) || M.session.find(p => p[1] === k))[0];
const O = { state: legacy('streemuplay'), recovery: legacy('streemuplay-recovery'), hdmi: legacy('streemuplay-hdmi'), queue: legacy('streemuplay-diagnostic-queue'),
  identity: legacy('sp-stream-identity'), settings: legacy('sp-stream-settings'), reopen: legacy('sp-reopen') };

// 1. Move cada chave antiga para a nova, sem alterar o valor, e apaga a antiga.
{
  const l = new Store({ [O.state]: '{"base":"http://192.168.0.2:3000","token":"x"}', [O.recovery]: '{"a":1}', [O.hdmi]: '3',
    [O.queue]: '[]', [O.identity]: '{"uid":"u","cert":"c"}', [O.settings]: '{"fps":60}', 'selected-game': 'g1' });
  const s = new Store({ [O.reopen]: 'yes' });
  const r = mig(l, s);
  assert.deepEqual(r, { local: 6, session: 1 });
  assert.equal(l.getItem('streemuplay'), '{"base":"http://192.168.0.2:3000","token":"x"}');
  assert.equal(l.getItem('streemuplay-recovery'), '{"a":1}'); assert.equal(l.getItem('streemuplay-hdmi'), '3');
  assert.equal(l.getItem('sp-stream-identity'), '{"uid":"u","cert":"c"}'); assert.equal(l.getItem('sp-stream-settings'), '{"fps":60}');
  assert.equal(s.getItem('sp-reopen'), 'yes');
  for (const [from] of M.local) assert.equal(l.getItem(from), null, from + ' deveria ter sido apagada');
  assert.equal(l.getItem('selected-game'), 'g1', 'chave que não mudou de nome fica como está');
  // 2. Repetir não muda nada (idempotente).
  const before = JSON.stringify([...l.map]);
  assert.deepEqual(mig(l, s), { local: 0, session: 0 });
  assert.equal(JSON.stringify([...l.map]), before);
}
// 3. Chave nova já existe e é diferente: a nova manda e a antiga fica (nada é perdido nem sobrescrito).
{
  const l = new Store({ [O.state]: 'antigo', streemuplay: 'novo' });
  assert.deepEqual(mig(l, new Store()), { local: 0, session: 0 });
  assert.equal(l.getItem('streemuplay'), 'novo'); assert.equal(l.getItem(O.state), 'antigo');
  // igual nas duas: a antiga é apagada depois de conferir
  const same = new Store({ [O.state]: 'x', streemuplay: 'x' });
  assert.equal(mig(same, new Store()).local, 1); assert.equal(same.getItem(O.state), null);
}
// 4. A escrita não vale (cota cheia, setItem que não grava): a chave antiga permanece e nada quebra.
{
  const bad = new Store({ [O.state]: 'valor' }); bad.setItem = () => {};
  assert.deepEqual(mig(bad, new Store()), { local: 0, session: 0 }); assert.equal(bad.getItem(O.state), 'valor');
  const throwing = new Store({ [O.state]: 'valor' }); throwing.setItem = () => { throw new Error('QuotaExceededError'); };
  assert.doesNotThrow(() => M.migrate(throwing, new Store())); assert.equal(throwing.getItem(O.state), 'valor');
  const broken = { getItem() { throw new Error('SecurityError'); } };
  assert.doesNotThrow(() => M.migrate(broken, broken));
}
// 5. Armazenamento indisponível (acessar window.localStorage lança) ou ausente.
{
  const win = {}; Object.defineProperty(win, 'localStorage', { get() { throw new Error('denied'); } });
  Object.defineProperty(win, 'sessionStorage', { get() { throw new Error('denied'); } });
  assert.doesNotThrow(() => load(win));
  assert.deepEqual(mig(null, null), { local: 0, session: 0 });
}
// 6. Com window, migra sozinho ao carregar.
{
  const l = new Store({ [O.hdmi]: '2' }); load({ localStorage: l, sessionStorage: new Store() });
  assert.equal(l.getItem('streemuplay-hdmi'), '2'); assert.equal(l.getItem(O.hdmi), null);
}
// 7. ES5: nada de sintaxe que a engine antiga da TV não entende.
assert.ok(!/=>|\b(let|const|class)\b|`|\.\.\.|\basync\b|\bawait\b/.test(source.replace(/\/\*[\s\S]*?\*\//g, '')), 'storage-migration.js precisa ser ES5');
// 8. Todo ponto de entrada que lê essas chaves carrega o script antes dos outros; ele entra no pacote da TV.
for (const [f, tag] of [['tv/index.html', '<script src="storage-migration.js"></script>'], ['tv/hub.html', '<script src="storage-migration.js"></script>'],
  ['tv/stream-engine/engine.html', '<script src="../storage-migration.js"></script>']]) {
  const html = read(f); assert.ok(html.includes(tag), f + ' não carrega storage-migration.js');
}
assert.ok(read('tv/index.html').indexOf('storage-migration.js') < read('tv/index.html').indexOf('app.js'), 'migrar antes de app.js ler as chaves');
assert.ok(read('tv/stream-engine/engine.html').indexOf('storage-migration.js') < read('tv/stream-engine/engine.html').indexOf('engine.js'), 'migrar antes de engine.js ler a identidade');
assert.ok(read('src/StreemuPlay.Host/TvInstaller.cs').includes('"storage-migration.js"'), 'TvInstaller.Files');
assert.ok(read('scripts/Empacotar-TV.ps1').includes("'storage-migration.js'"), 'Empacotar-TV.ps1');
assert.ok(read('scripts/Verificar-Pacote.py').includes("'storage-migration.js'"), 'Verificar-Pacote.py');
// As chaves antigas listadas aqui são todas as que o app lia antes do rebrand e que mudaram de nome.
for (const k of ['streemuplay', 'streemuplay-recovery', 'streemuplay-hdmi', 'streemuplay-diagnostic-queue', 'sp-stream-identity', 'sp-stream-settings'])
  assert.ok(M.local.some(p => p[1] === k), k);
assert.ok(O.identity !== 'sp-stream-identity' && O.state !== 'streemuplay');
console.log('PASS: migração de localStorage/sessionStorage (cópia verificada, idempotente, tolerante a falha, ES5, incluída em todas as páginas).');
