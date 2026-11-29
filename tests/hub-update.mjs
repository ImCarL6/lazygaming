import assert from 'node:assert/strict';
import vm from 'node:vm';
import {readFileSync} from 'node:fs';
import {join} from 'node:path';

// Execute the entire Central script, including startup and its real event bindings.
const elements = new Map(), timers = new Map(), requests = [], listeners = {};
let timerId = 0, reply, pendingPick;
class Element {
  constructor(tag = 'div') { this.tagName = tag; this.children = []; this.dataset = {}; this.value = ''; this.hidden = false; this.classList = {add(){},remove(){},toggle(){}}; }
  set id(value) { this._id = value; elements.set(value, this); } get id() { return this._id; }
  append(...nodes) { for (const node of nodes) if (node && typeof node === 'object') node.parent = this; this.children.push(...nodes); }
  replaceChildren(...nodes) { this.children = []; this.append(...nodes); }
  setAttribute() {} toggleAttribute() {} addEventListener(name, fn) { this['on' + name] = fn; }
  closest(tag) { return this.tagName === tag ? this : this.parent?.closest(tag); }
  focus() { this.focused = true; } dispatchEvent() { this.inputDispatched = true; }
  showModal() { this.open = true; } close() { this.open = false; this.onclose?.(); } scrollIntoView() {}
  reset() { for (const id of ['addTitle','addExecutable','addContent','addCover','addBackdrop']) elements.get(id).value = ''; }
  querySelectorAll() { return []; }
}
const uiRoot = process.argv[2] || 'tv';
const html = readFileSync(join(uiRoot,'hub.html'), 'utf8');
for (const match of html.matchAll(/id="([^"]+)"/g)) { const node = new Element(); node.id = match[1]; }
const views = [...html.matchAll(/data-view="([^"]+)"/g)].map(m => Object.assign(new Element('button'), {dataset:{view:m[1]}}));
const picks = [...html.matchAll(/data-pick="([^"]+)" data-target="([^"]+)"/g)].map(m => Object.assign(new Element('button'), {dataset:{pick:m[1],target:m[2]}}));
const sections = ['library','folders','add','system'].map(id => elements.get('view-' + id));
const $ = id => { assert.ok(elements.has(id), 'element exists: ' + id); return elements.get(id); };
const snapshot = {games:[],registrations:[],folders:[],preferences:{steam:false,automatic:false,intervalMinutes:5,folders:[]},notes:[],lastScan:null};
const response = (value, status = 200) => ({ok:status < 400,status,json:async()=>value});
function abortable(signal, work) { return new Promise((resolve,reject) => { signal.addEventListener('abort', () => reject(Object.assign(Error('aborted'), {name:'AbortError'})), {once:true}); work(resolve,reject); }); }
const ctx = {
  AbortController, Event, Map, JSON, Error, Object, Number, Date,
  document:{getElementById:$,createElement:tag=>new Element(tag),visibilityState:'visible',body:new Element(),
    querySelector:()=>new Element(),querySelectorAll:query=>query === '[data-view]' ? views : query === '[data-pick]' ? picks : query === '.view' ? sections : []},
  window:{addEventListener:(name,fn)=>listeners[name]=fn},
  location:{hash:'',pathname:'/hub.html'},history:{replaceState(){}},sessionStorage:{getItem(){return null;},setItem(){}},
  SPControllerArt:{family:()=> 'generic',render(){}},SPNotices:{show:(node,text)=>{node.textContent=text;node.hidden=!text;}},
  setTimeout:(fn,ms)=>{timers.set(++timerId,{fn,ms});return timerId;},clearTimeout:id=>timers.delete(id),setInterval(){},
  fetch:async(path,options)=>{
    const body = options.body && JSON.parse(options.body); requests.push({path,body});
    if (reply) return reply(path, options);
    if (path === '/api/hub/pick') return abortable(options.signal, resolve=>pendingPick=resolve);
    if (path === '/api/hub/setup') return response({preferences:{setupCompleted:true},controller:{kind:'xinput'},reopenAvailable:false});
    if (path === '/api/hub/import') return response({...snapshot,games:[{id:'local-fixture',name:body.title || 'Ficha',available:true,enabled:true}]});
    return response(snapshot);
  }
};
vm.createContext(ctx); vm.runInContext(readFileSync(join(uiRoot,'brand.js'),'utf8'), ctx); vm.runInContext(readFileSync(join(uiRoot,'hub.js'),'utf8'), ctx);
const flush = ()=>new Promise(resolve=>setImmediate(resolve));
await flush();
assert.equal($('connection').textContent,'Pronto','script completo iniciou: ' + $('notice').textContent);

// Seção Atualizações da Central: interruptor, versão, estados e botões.
const base = {enabled:true,version:'0.28.5',state:'idle',latest:null,reason:null,blockers:[],portable:false,lastChecked:null,notice:null,canApply:false,working:false,upToDate:false};
function estado(info) { ctx.updateRender({...base,...info}); return { versao: $('updateVersion').textContent, status: $('updateStatus').textContent, nota: $('updateNote').textContent,
  aviso: $('updateNotice').hidden ? null : $('updateNotice').textContent, ligado: $('updateAuto').checked, procurar: !$('updateCheck').disabled, atualizar: !$('updateApply').hidden && !$('updateApply').disabled }; }

// Texto honesto: "mais recente" só com consulta bem-sucedida (upToDate); antes da primeira consulta, sem release ou com erro, texto neutro.
let e = estado({});
assert.equal(e.versao,'Versão instalada: 0.28.5'); assert.doesNotMatch(e.status,/mais recente/,'antes da primeira consulta não afirma'); assert.match(e.status,/Ainda não procuramos/); assert.match(e.nota,/Procurar agora/);
assert.equal(e.ligado,true); assert.equal(e.procurar,true); assert.equal(e.atualizar,false);
e = estado({lastChecked:'2030-01-01T12:00:00Z'});
assert.doesNotMatch(e.status,/mais recente/,'consulta sem confirmação (sem release ou erro) não afirma'); assert.match(e.status,/Não foi possível confirmar/);
e = estado({lastChecked:'2030-01-01T12:00:00Z',reason:'Sem conexão com o servidor de atualizações.'}); assert.match(e.nota,/Sem conexão/,'o motivo aparece');
e = estado({lastChecked:'2030-01-01T12:00:00Z',upToDate:true}); assert.match(e.status,/mais recente/,'consulta bem-sucedida sem versão nova afirma'); assert.equal(e.nota,'');
e = estado({state:'ready',latest:'0.29.0',canApply:false,working:true});
assert.equal(e.procurar,false,'trabalho em andamento desliga Procurar'); assert.equal(e.atualizar,false,'e Atualizar');
e = estado({enabled:false});
assert.equal(e.ligado,false,'interruptor reflete o desligado');
e = estado({state:'available',latest:'0.29.0',canApply:true});
assert.match(e.status,/0\.29\.0/); assert.match(e.nota,/instalada sozinha/); assert.equal(e.atualizar,true);
e = estado({enabled:false,state:'available',latest:'0.29.0',canApply:true});
assert.match(e.nota,/desligada/,'desligado explica que só instala a pedido'); assert.equal(e.atualizar,true);
e = estado({state:'checking'}); assert.match(e.status,/Procurando/); assert.equal(e.procurar,false,'não procura de novo enquanto procura');
e = estado({state:'downloading',latest:'0.29.0',canApply:false}); assert.match(e.status,/Baixando/); assert.equal(e.procurar,false); assert.equal(e.atualizar,false);
e = estado({state:'ready',latest:'0.29.0',canApply:true,blockers:['há um jogo aberto','a TV está conectada']});
assert.match(e.nota,/há um jogo aberto; a TV está conectada/,'diz o que está impedindo'); assert.equal(e.atualizar,true);
e = estado({state:'ready',latest:'0.29.0',canApply:true}); assert.match(e.status,/pronta para instalar/);
e = estado({state:'installing',latest:'0.29.0',canApply:false}); assert.match(e.status,/Instalando/); assert.match(e.nota,/abre de novo/); assert.equal(e.atualizar,false);
e = estado({state:'failed',latest:'0.29.0',reason:'O pacote baixado não passou na conferência.',canApply:true});
assert.match(e.status,/Não foi possível atualizar/); assert.match(e.nota,/conferência/);
e = estado({state:'failed',reason:'Sem conexão com o servidor de atualizações.'});
assert.match(e.status,/procurar/); assert.match(e.nota,/Sem conexão/);
e = estado({state:'available',latest:'0.29.0',portable:true,canApply:false});
assert.match(e.nota,/portátil/); assert.equal(e.atualizar,false,'cópia portátil só recebe aviso');

// Atualizar agora responde na hora (o download segue no PC): a Central acompanha o progresso mesmo com outra operação em andamento
// e continua ao reabrir a aba.
vm.runInContext("view = 'system'", ctx);
requests.length = 0; let progress = {...base,state:'downloading',latest:'0.29.0',working:true,canApply:false};
reply = async (path) => path === '/api/hub/update/apply' ? response({...progress}) : response({...progress});
await $('updateApply').onclick(); await flush();
assert.equal(requests.at(-1).path,'/api/hub/update/apply'); assert.match($('updateStatus').textContent,/Baixando/,'resposta imediata mostra o download'); assert.equal($('updateCheck').disabled,true);
requests.length = 0; vm.runInContext('working = true', ctx);
await ctx.updatePoll(); assert.deepEqual(requests.map(r => r.path),['/api/hub/update'],'acompanha mesmo com outra operação da Central em andamento (working)');
vm.runInContext('working = false', ctx);
progress = {...base,state:'ready',latest:'0.29.0',working:true};
await ctx.updatePoll(); assert.match($('updateStatus').textContent,/pronta para instalar/); requests.length = 0;
await ctx.updatePoll(); assert.equal(requests.length,1,'working sem fase transitória também continua acompanhando');
progress = {...base,state:'installing',latest:'0.29.0',working:false};
await ctx.updatePoll(); requests.length = 0; await ctx.updatePoll(); assert.equal(requests.length,1,'installing continua acompanhando');
progress = {...base,state:'idle',latest:'0.29.0',upToDate:false};
await ctx.updatePoll(); requests.length = 0; await ctx.updatePoll(); assert.equal(requests.length,0,'parado, não consulta o PC à toa');
// Sem sobreposição: um pedido de acompanhamento por vez.
progress = {...base,state:'downloading',latest:'0.29.0',working:true}; await ctx.updateRefresh(); requests.length = 0;
let finish; reply = () => new Promise(resolve => finish = () => resolve(response({...progress})));
const first = ctx.updatePoll(); const second = ctx.updatePoll(); await flush();
assert.equal(requests.length,1,'acompanhamento não se sobrepõe'); finish(); await first; await second;
// Reabrir a aba lê o estado de novo e retoma o acompanhamento.
reply = async () => response({...progress}); await ctx.updateRefresh(); requests.length = 0; await ctx.updatePoll();
assert.equal(requests.length,1,'depois de reabrir a aba o acompanhamento continua');
vm.runInContext("view = 'library'", ctx); requests.length = 0; await ctx.updatePoll(); assert.equal(requests.length,0,'fora da aba Sistema não consulta');
vm.runInContext("view = 'system'", ctx);
// Pedido que falha (ex.: a Central desistiu): o estado real vem de uma nova leitura.
requests.length = 0; reply = async (path) => path === '/api/hub/update/apply' ? response({error:'demorou'},500) : response({...progress});
await $('updateApply').onclick(); await flush();
assert.deepEqual(requests.map(r => r.path),['/api/hub/update/apply','/api/hub/update'],'após falha relê o estado do PC'); assert.match($('updateStatus').textContent,/Baixando/);

// Aviso único: aparece, é confirmado ao PC uma vez e continua na tela até recarregar.
requests.length = 0; reply = async () => response({...base});
e = estado({notice:{kind:'updated',version:'0.29.0',reason:null}});
assert.equal(e.aviso,'Atualizado para a versão 0.29.0.'); await flush();
assert.equal(requests.filter(r => r.path === '/api/hub/update/ack').length,1,'confirmou o aviso ao PC');
e = estado({notice:null}); assert.equal(e.aviso,'Atualizado para a versão 0.29.0.','aviso continua visível depois que o PC o apagou');
await flush(); assert.equal(requests.filter(r => r.path === '/api/hub/update/ack').length,1,'não confirma de novo');
e = estado({notice:{kind:'failed',version:'0.29.0',reason:'A versão nova não confirmou que abriu.'}});
assert.match(e.aviso,/não foi concluída/); assert.match(e.aviso,/não confirmou/);
await flush(); assert.equal(requests.filter(r => r.path === '/api/hub/update/ack').length,2,'outro aviso na mesma página também é confirmado');

// Uma leitura que falha esconde a seção; a próxima que funciona a mostra de novo.
$('updatePanel').hidden = true; reply = async () => response({...base}); await ctx.updateRefresh();
assert.equal($('updatePanel').hidden,false,'a seção volta quando o PC responde');

// Os controles chamam os endpoints certos e nenhum envia dado pessoal.
requests.length = 0;
reply = async (path, options) => response({...base,enabled:JSON.parse(options.body || '{}').autoUpdate ?? true});
$('updateAuto').checked = false; await $('updateAuto').onchange(); await flush();
assert.deepEqual(requests.at(-1),{path:'/api/hub/update',body:{autoUpdate:false}});
assert.equal($('updateAuto').checked,false,'o estado devolvido pelo PC manda no interruptor');
$('updateAuto').checked = true; await $('updateAuto').onchange(); await flush();
assert.deepEqual(requests.at(-1),{path:'/api/hub/update',body:{autoUpdate:true}});
await $('updateCheck').onclick(); await flush(); assert.equal(requests.at(-1).path,'/api/hub/update/check'); assert.deepEqual(requests.at(-1).body,{});
await $('updateApply').onclick(); await flush(); assert.equal(requests.at(-1).path,'/api/hub/update/apply');

// Falha ao ligar/desligar mostra o erro e não finge que salvou.
reply = async () => response({error:'Escolha ligar ou desligar a atualização automática.'},400);
await $('updateAuto').onchange(); await flush();
assert.match($('notice').textContent,/Escolha ligar ou desligar/);
// O interruptor só mostra o que está salvo: recusado (outra operação) ou com falha, volta ao valor do PC.
assert.equal(vm.runInContext('updateInfo.enabled', ctx),true);
$('updateAuto').checked = false; await $('updateAuto').onchange(); await flush();
assert.equal($('updateAuto').checked,true,'gravação que falhou (e releitura também) volta ao valor salvo');
requests.length = 0; vm.runInContext('working = true', ctx);
$('updateAuto').checked = false; await $('updateAuto').onchange(); await flush();
assert.equal(requests.length,0,'recusado com outra operação em andamento'); assert.equal($('updateAuto').checked,true,'e o interruptor volta ao valor salvo');
vm.runInContext('working = false', ctx);

console.log('PASS: Central mostra interruptor, versão, estados, bloqueios e aviso único das atualizações.');
