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
  LGControllerArt:{family:()=> 'generic',render(){}},LGNotices:{show:(node,text)=>{node.textContent=text;node.hidden=!text;}},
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

// Estados da seção Streemu da Central (P3).
function estado(info) { ctx.streemuRender(info); return { oculto: $('streemuPanel').hidden, status: $('streemuStatus').textContent, nota: $('streemuNote').textContent,
  codigo: $('streemuCode').hidden ? null : $('streemuCode').textContent, mensagem: $('streemuMessage').hidden ? null : $('streemuMessage').textContent,
  conectar: !$('streemuConnect').hidden, cancelar: !$('streemuCancel').hidden, desconectar: !$('streemuDisconnect').hidden }; }

let e = estado({disponivel:false,estado:'indisponivel'});
assert.equal(e.oculto,true,'sem ponte (teste automático) a seção some');
e = estado({disponivel:true,estado:'nao-instalado'});
assert.equal(e.oculto,false); assert.equal(e.status,'Streemu não instalado'); assert.equal(e.conectar,false,'sem Streemu não há como conectar');
e = estado({disponivel:true,estado:'desconectado'});
assert.equal(e.status,'Não conectado'); assert.equal(e.conectar,true); assert.equal(e.cancelar,false); assert.equal(e.desconectar,false); assert.equal(e.codigo,null);
e = estado({disponivel:true,estado:'desconectado',mensagem:'O Streemu não respondeu. Abra o Streemu.'});
assert.equal(e.mensagem,'O Streemu não respondeu. Abra o Streemu.','a falha do pedido anterior aparece com a próxima ação');
e = estado({disponivel:true,estado:'pareando',codigo:'123456'});
assert.match(e.status,/Aguardando a sua permissão/); assert.equal(e.codigo,'Código 123 456'); assert.equal(e.cancelar,true); assert.equal(e.conectar,false);
e = estado({disponivel:true,estado:'conectado',canal:true});
assert.equal(e.status,'Conectado'); assert.equal(e.desconectar,true); assert.equal(e.codigo,null); assert.match(e.nota,/Pronto para transmitir/);
e = estado({disponivel:true,estado:'conectado',canal:false});
assert.match(e.nota,/Abra o Streemu/,'pareado com o Streemu fechado explica o que fazer');
e = estado({disponivel:true,estado:'conectado',canal:true,aoVivo:true});
assert.equal(e.status,'Conectado · live no ar');

// Os botões chamam os endpoints certos.
requests.length = 0;
reply = async path => response({disponivel:true,estado:path.endsWith('/conectar') ? 'pareando' : 'desconectado',codigo:'654321'});
await $('streemuConnect').onclick(); await flush();
assert.equal(requests.at(-1).path,'/api/hub/streemu/conectar');
assert.equal($('streemuCode').textContent,'Código 654 321');
await $('streemuCancel').onclick(); await flush();
assert.equal(requests.at(-1).path,'/api/hub/streemu/cancelar');
reply = async () => response({disponivel:true,estado:'desconectado'});
await $('streemuDisconnect').onclick(); await flush();
assert.equal(requests.at(-1).path,'/api/hub/streemu/desconectar');
assert.match($('notice').textContent,/Desconectado do Streemu/);
console.log('PASS: seção Streemu da Central (sem ponte, não instalado, desconectado, pareando com código, conectado, ao vivo) e ações.');
