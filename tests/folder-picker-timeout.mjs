import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import vm from 'node:vm';

const source = readFileSync('tv/app.js', 'utf8');
const requests = [];
const context = {desktop:true, base:'http://127.0.0.1:47832', SPCrypto:{nonce:()=> 'fixture'},
  request:async (url, options, timeout) => { requests.push({url, options, timeout}); return {path:null}; }};
vm.createContext(context);
vm.runInContext(source.slice(source.indexOf('async function api('), source.indexOf('function button(')), context);
// Fase 2 do controle: o launcher do PC não abre mais o seletor do Windows (que tirava o foco do launcher). Só a Central web (hub.js) o usa.
for (const file of ['tv/app.js', 'tv/advanced.js', 'tv/first-run.js']) assert.ok(!readFileSync(file, 'utf8').includes('/api/hub/pick'), file + ' não chama o seletor do Windows');
assert.ok(!source.includes('600000'), 'sem prazo de dez minutos esperando o seletor nativo');
await context.api('/api/files/list', {path:'D:/Jogos', kind:'folder'});
assert.equal(requests.at(-1).timeout,5000,'o navegador de pastas espera mais que o limite de 3 s do PC, que já responde com o motivo');
await context.api('/api/status');
assert.equal(requests.at(-1).timeout,5000,'status continua detectando conexão indisponível rapidamente');
await context.api('/api/launcher/input');
assert.equal(requests.at(-1).timeout,25000,'long polling preservado');
for (const path of ['/api/hub/scan', '/api/hub/settings']) {
  await context.api(path, {});
  assert.equal(requests.at(-1).timeout,30000,path + ' espera a busca de jogos terminar');
}
// stop(): só a recusa do jogo oferece forçar; jogo que saiu da lista conta como fechado.
const from = source.indexOf('async function stop('), stopSource = source.slice(from, source.indexOf('async function play('));
const runStop = async (failure, games = []) => {
  const calls = [], asked = [];
  const c = {calls, asked, message() {}, setTimeout: f => f(), ask: async title => { asked.push(title); return false; },
    api: async path => { calls.push(path); if (path === '/api/status') return {state:{games}}; if (failure) throw failure; return {}; }};
  vm.createContext(c); vm.runInContext(stopSource, c);
  let result, error; try { result = await c.stop({id:'jogo'}); } catch (e) { error = e; }
  return {result, error, asked};
};
const offline = Object.assign(Error('sem rede'), {retryable:true});
let outcome = await runStop(offline); assert.equal(outcome.error, offline); assert.equal(outcome.asked.length, 0, 'falha de rede não oferece forçar');
outcome = await runStop(Object.assign(Error('erro'), {status:500})); assert.equal(outcome.asked.length, 0, 'erro do PC não oferece forçar');
outcome = await runStop(Object.assign(Error('Jogo desconhecido.'), {status:409})); assert.equal(outcome.error.message, 'Jogo desconhecido.'); assert.equal(outcome.asked.length, 0, 'outro 409 não oferece forçar');
outcome = await runStop(Object.assign(Error('O jogo não aceitou fechar pela janela.'), {status:409})); assert.equal(outcome.asked.length, 1, 'PC antigo, sem código, ainda oferece forçar');
outcome = await runStop(Object.assign(Error('não fechou'), {status:409, code:'close-refused'})); assert.equal(outcome.result, false); assert.equal(outcome.asked.length, 1, 'recusa do jogo oferece forçar');
outcome = await runStop(null); assert.equal(outcome.result, true, 'jogo fora da lista conta como fechado');
console.log('PASS: launcher sem seletor nativo; prazos de status, input e navegador de pastas preservados.');
