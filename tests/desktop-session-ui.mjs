import assert from 'node:assert/strict';
import vm from 'node:vm';
import {readFileSync} from 'node:fs';
// initialize(): janela nativa do PC que não consegue a sessão avisa o host (que reabre com token novo)
// em vez de ficar na tela "Conectar ao PC".
const source=readFileSync('tv/app.js','utf8');
const start=source.indexOf('async function initialize()');
const initialize=source.slice(start,source.indexOf('// Entrada HID do auxiliar',start));
function fixture({fail,native,token,broken}){
 const calls={lost:0,consumed:0,removed:[],requests:[]};
 const node={hidden:false,appendChild(){}};
 const context={URLSearchParams,Promise,Error,local:true,desktop:!token,session:null,base:'',inputClient:'c'.repeat(32),
  location:{hash:token?'#desktop='+token:'',origin:'http://127.0.0.1:47831',pathname:'/'},
  localStorage:{setItem(){if(broken)throw Error('cheio');},removeItem:k=>calls.removed.push(k)},history:{replaceState(){}},document:{title:'',documentElement:{classList:{add(){}}},readyState:'complete'},
  window:native?{SPNativeDesktop:{sessionLost:()=>{calls.lost++;}}}:{},
  SPBrand:{name:'T'},$:()=>node,button:()=>node,api:async()=>({}),run(){},syncLauncher(){},prepareLauncherSounds(){if(broken)throw Error('tela');},renderPadGlyphs(){},focusControl(){},message(){},
  consumeLauncherCommand:async()=>{calls.consumed++;},autoPair:async()=>true,syncSetupLook(){},connect(){},refresh(){},focusSelectedGame(){},
  request:async(url,options,timeout)=>{calls.requests.push({url,timeout});if(fail)throw Error('timeout');return{accepted:true};}};
 vm.createContext(context);vm.runInContext(initialize.replace(/\n\s*if \(window\.SPFirstRun\)[^\n]*/,''),context);
 return{context,calls};
}
let f=fixture({fail:true,native:true,token:'abc'});await f.context.initialize();
assert.equal(f.calls.lost,1,'janela nativa sem sessão avisa o host');assert.equal(f.calls.consumed,0,'sem sessão não busca pedido nenhum');
assert.equal(f.context.desktop,false);assert.deepEqual(f.calls.removed,['desktop-client']);
assert.equal(f.calls.requests[0].timeout,15000,'host ocupado ao iniciar o jogo tem mais que 5 s para responder');
f=fixture({fail:true,native:false,token:'abc'});await f.context.initialize();
assert.equal(f.calls.lost,0,'navegador comum não tem o canal nativo e não quebra');
f=fixture({fail:false,native:true,token:'abc'});await f.context.initialize();
assert.equal(f.calls.lost,0,'sessão aceita não avisa perda');assert.equal(f.context.desktop,true);
assert.equal(f.calls.consumed,1,'com a sessão aceita a janela busca o pedido do host (abrir a Central) depois da biblioteca');
f=fixture({fail:false,native:true,token:'abc',broken:true});await f.context.initialize();
assert.equal(f.calls.lost,0,'erro ao montar a tela não pede outra sessão (recarregaria sem parar)');
assert.equal(f.context.desktop,true);assert.equal(f.context.session.desktop,true,'a sessão aceita continua valendo');
console.log('PASS: janela do PC sem sessão pede token novo ao host em vez de ficar na tela de conexão.');
// A mensagem de resposta ilegível traz o código HTTP (diagnóstico do "O PC não respondeu corretamente").
const requestSource = source.slice(source.indexOf('async function request('), source.indexOf('async function proof('));
const rctx = { AbortController, setTimeout, clearTimeout, Error, TypeError, JSON, Object, fetch: async () => ({ ok: true, status: 200, text: async () => '' }) };
vm.createContext(rctx); vm.runInContext(requestSource, rctx);
await assert.rejects(rctx.request('http://x/api', {}), /não respondeu corretamente \(HTTP 200\)/);
rctx.fetch = async () => ({ ok: true, status: 200, headers: { get: () => 'text/html' }, text: async () => '<html>x' });
const unreadable = await rctx.request('http://127.0.0.1:47831/api/displays/game', {}).catch(e => e);
assert.ok(unreadable.stack.includes('rota=/api/displays/game') && unreadable.stack.includes('tipo=text/html') && unreadable.stack.includes('corpo="<html>x"'), 'o diagnóstico leva rota, tipo e começo do corpo');
assert.ok(!unreadable.message.includes('rota='), 'a mensagem para quem usa não muda');
console.log('PASS: resposta ilegível informa o código HTTP (e o diagnóstico leva rota, tipo e começo do corpo).');
