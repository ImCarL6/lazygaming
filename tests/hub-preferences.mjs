import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {readFileSync,writeFileSync,mkdirSync,rmSync} from 'node:fs';
import {join,resolve} from 'node:path';
import {tmpdir} from 'node:os';
import {createHmac,randomBytes} from 'node:crypto';

// Host real em modo de teste (porta isolada, dados em %TEMP%): cada caminho que grava as preferências do PC
// precisa preservar o que não enviou, inclusive AutoUpdate desligado e campos que só uma versão mais nova conhece.
const port=47985,base=`http://127.0.0.1:${port}`,data=join(tmpdir(),'streemuplay-test-'+port);
rmSync(data,{recursive:true,force:true});mkdirSync(join(data,'library'),{recursive:true});
writeFileSync(join(data,'library','settings.json'),JSON.stringify({Folders:[],Steam:false,Automatic:false,IntervalMinutes:5}));
writeFileSync(join(data,'library','local-games.json'),'[]');
const file=join(data,'pc-settings.json');
// Perfil com tudo fora do padrão (booleanos invertidos, AutoUpdate desligado) mais um campo do futuro.
const seeded={DisplayPath:'test-display',RestoreTvState:true,ControllerSource:'dualsense',AudioDeviceId:'keep',Enabled:false,TvIntegrationEnabled:true,SetupCompleted:true,
  SamsungHintDismissed:true,ConfirmBackOverride:true,DualSenseBluetoothFeatures:false,BlockSteamGuide:false,TvAutoInstall:true,TizenToolsPath:'C:\\Ferramentas',TvAddress:'192.168.0.50',
  TvSetupResume:true,AutoUpdate:false,CampoDoFuturo:{a:[1,2,3]}};
writeFileSync(file,JSON.stringify(seeded));
const read=()=>JSON.parse(readFileSync(file,'utf8'));
const child=spawn('dotnet',[resolve('src/StreemuPlay.Host/bin/Debug/net10.0-windows/StreemuPlay.Host.dll'),'--preview-library'],{env:{...process.env,STREEMUPLAY_PORT:String(port)},windowsHide:true,stdio:['ignore','pipe','pipe']});
let logs='';child.stdout.on('data',b=>logs+=b);child.stderr.on('data',b=>logs+=b);
let key,cookie;
async function call(route,body,headers={}){const response=await fetch(base+route,{method:body===undefined?'GET':'POST',headers:{'Content-Type':'application/json',...headers},body:body===undefined?undefined:JSON.stringify(body)});const text=await response.text();let value;try{value=JSON.parse(text);}catch{}return {response,value,text};}
async function signed(route,body){const time=String(Date.now()),nonce=randomBytes(16).toString('hex'),text=body===undefined?'':JSON.stringify(body),method=body===undefined?'GET':'POST';return call(route,body,{'X-SP-Time':time,'X-SP-Nonce':nonce,'X-SP-Signature':createHmac('sha256',Buffer.from(key,'hex')).update(`${method}\n${route}\n${time}\n${nonce}\n${text}`).digest('hex')});}
const hub=(route,body)=>call(route,body,{Cookie:cookie,Origin:base});
function same(expected,label){const now=read();for(const [name,value] of Object.entries(expected))assert.deepEqual(now[name],value,`${label}: ${name} mudou`);}
try{
 for(let i=0;i<100;i++){try{if((await fetch(base+'/api/discover')).ok)break;}catch{}if(child.exitCode!==null)throw Error(logs);await new Promise(r=>setTimeout(r,100));}
 key=JSON.parse(readFileSync(join(data,'pc-command.json'),'utf8')).Key;
 const url=(await signed('/api/hub/open',{})).value.url,token=new URL(url).hash.slice(1);
 const session=await call('/hub-session',{token},{Origin:base});assert.equal(session.response.status,200);cookie=session.response.headers.get('set-cookie').split(';')[0];

 // Abrir o host com o arquivo existente não regrava nada.
 same(seeded,'abertura');
 assert.equal((await hub('/api/hub/update')).value.enabled,false,'a Central enxerga a atualização automática desligada');

 // Salvar só um campo (como faz o app da TV, que nunca conheceu AutoUpdate): o resto fica.
 let r=await hub('/api/hub/pc-settings',{restoreTvState:false});
 assert.equal(r.response.status,200,JSON.stringify(r.value));
 same({...seeded,RestoreTvState:false},'pc-settings parcial');
 // Perfil inteiro, mas sem AutoUpdate: continua desligado.
 const full={...seeded};delete full.AutoUpdate;delete full.CampoDoFuturo;delete full.Enabled;delete full.SetupCompleted;
 r=await hub('/api/hub/pc-settings',{...full,restoreTvState:true,displayPath:'test-display'});
 assert.equal(r.response.status,200,JSON.stringify(r.value));
 assert.equal(read().AutoUpdate,false,'pc-settings sem autoUpdate não religa a atualização');
 assert.equal(read().Enabled,false,'pc-settings não mexe em Enabled');
 assert.equal(read().SetupCompleted,true,'pc-settings não reabre a configuração inicial');
 // O campo autoUpdate enviado ali é ignorado: só /api/hub/update grava.
 r=await hub('/api/hub/pc-settings',{autoUpdate:true});
 assert.equal(read().AutoUpdate,false,'autoUpdate no pc-settings é ignorado');
 // Valor inválido é recusado sem gravar nada.
 const before=readFileSync(file,'utf8');
 r=await hub('/api/hub/pc-settings',{controllerSource:'invalido'});
 assert.ok(r.response.status>=400,'valor inválido recusado');assert.equal(readFileSync(file,'utf8'),before,'recusa não grava');

 // Cada outro caminho de salvamento.
 r=await hub('/api/hub/integration',{blockSteamGuide:true});assert.equal(r.response.status,200);
 assert.equal(read().BlockSteamGuide,true);assert.equal(read().AutoUpdate,false);
 r=await hub('/api/hub/activity',{enabled:true});assert.equal(r.response.status,200);
 assert.equal(read().Enabled,true);assert.equal(read().ControllerSource,'dualsense');assert.equal(read().AutoUpdate,false);
 r=await hub('/api/hub/samsung-hint/dismiss',{});assert.equal(r.response.status,200);assert.equal(read().SamsungHintDismissed,true);
 r=await hub('/api/hub/samsung-hint/resume',{});assert.equal(r.response.status,200);assert.equal(read().SamsungHintDismissed,false);
 assert.equal(read().AutoUpdate,false,'retomada da TV não religa a atualização');
 assert.equal(read().TvAddress,'192.168.0.50');

 // Alternar a atualização automática pelo endpoint dela, e só ele.
 r=await hub('/api/hub/update',{autoUpdate:true});assert.equal(r.response.status,200);assert.equal(r.value.enabled,true);assert.equal(read().AutoUpdate,true);
 assert.equal(read().ControllerSource,'dualsense','ligar a atualização não mexe no resto');assert.deepEqual(read().CampoDoFuturo,{a:[1,2,3]});
 r=await hub('/api/hub/update',{autoUpdate:false});assert.equal(r.value.enabled,false);assert.equal(read().AutoUpdate,false);
 r=await hub('/api/hub/update',{});assert.equal(r.response.status,400,'pedido sem escolha é recusado');
 r=await hub('/api/hub/update',{autoUpdate:'sim'});assert.equal(r.response.status,400);
 assert.equal((await call('/api/hub/update',{autoUpdate:true})).response.status,401,'sem a sessão da Central não liga nem desliga');
 assert.equal(read().AutoUpdate,false);

 // Em modo de teste o atualizador fica desligado: procurar e atualizar não fazem nada e não gravam nada.
 const snapshot=readFileSync(file,'utf8');
 r=await hub('/api/hub/update/check',{});assert.ok(r.text.length>0,'resposta com corpo JSON');assert.equal(r.response.status,200);assert.equal(r.value.state,'idle');
 r=await hub('/api/hub/update/apply',{});assert.equal(r.response.status,200);
 assert.equal(readFileSync(file,'utf8'),snapshot,'procurar/atualizar não tocam nas preferências');

 // Campos desconhecidos sobrevivem a todos esses salvamentos.
 assert.deepEqual(read().CampoDoFuturo,{a:[1,2,3]},'campo do futuro continua no arquivo');
 console.log('PASS: cada caminho de salvamento preserva as preferências (AutoUpdate desligado, campos novos e ignorados), e o atualizador fica parado no modo de teste.');
}finally{if(child.exitCode===null){const ended=once(child,'exit');child.kill();await ended;}rmSync(data,{recursive:true,force:true});}
