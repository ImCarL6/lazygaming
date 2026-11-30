import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { readFileSync, rmSync, mkdirSync, writeFileSync, existsSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { tmpdir } from 'node:os';
import { createHmac, randomBytes } from 'node:crypto';

// Navegador de arquivos (fase 2) contra o app de verdade em --preview-library, porta e dados isolados (nunca a porta 47831 de produção).
// O app de teste não tem janela nativa, então não há cookie sp-desktop: aqui se prova o que NÃO passa (chave de comando local, chave da TV,
// sessão da Central web e requisição anônima). O caminho feliz, com a sessão da janela, roda no Host.Tests com as mesmas rotas.
const port = 47979, base = `http://127.0.0.1:${port}`, data = join(tmpdir(), 'streemuplay-test-' + port);
rmSync(data, { recursive: true, force: true });
mkdirSync(join(data, 'library'), { recursive: true });
writeFileSync(join(data, 'library', 'settings.json'), JSON.stringify({ Folders: [], Steam: false, Automatic: false, IntervalMinutes: 5 }));
writeFileSync(join(data, 'library', 'local-games.json'), '[]');
let key;
const child = spawn('dotnet', [resolve('src/StreemuPlay.Host/bin/Debug/net10.0-windows/StreemuPlay.Host.dll'), '--preview-library'], { env: { ...process.env, STREEMUPLAY_PORT: String(port) }, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
let logs = ''; child.stdout.on('data', b => logs += b); child.stderr.on('data', b => logs += b);
async function call(route, body, headers = {}) {
  const response = await fetch(base + route, { method: body === undefined ? 'GET' : 'POST', headers: { 'Content-Type': 'application/json', ...headers }, body: body === undefined ? undefined : JSON.stringify(body) });
  let value; try { value = await response.json(); } catch { } return { response, value };
}
async function signed(route, body, extra = {}) {
  const time = String(Date.now()), nonce = randomBytes(16).toString('hex'), text = body === undefined ? '' : JSON.stringify(body), method = body === undefined ? 'GET' : 'POST';
  return call(route, body, { 'X-SP-Time': time, 'X-SP-Nonce': nonce, 'X-SP-Signature': createHmac('sha256', Buffer.from(key, 'hex')).update(`${method}\n${route}\n${time}\n${nonce}\n${text}`).digest('hex'), ...extra });
}
try {
  for (let i = 0; i < 100; i++) { try { if ((await fetch(base + '/api/discover')).ok) break; } catch { } if (child.exitCode !== null) throw Error(logs); await new Promise(r => setTimeout(r, 100)); }
  const routes = [['/api/files/places'], ['/api/files/list', { path: 'C:\\', kind: 'folder' }], ['/api/files/preview', { path: 'C:\\x.png' }], ['/api/files/remember', { path: 'C:\\', kind: 'folder' }], ['/api/files/recent/clear', {}],
    // Teste com volta automática do controle (fase 4): mesmas regras das rotas de arquivos; só a janela do PC muda o tipo de controle.
    ['/api/pc-settings/trial'], ['/api/pc-settings/trial', { kind: 'swap', confirmBackOverride: true }], ['/api/pc-settings/trial/confirm', { id: 'x' }], ['/api/pc-settings/trial/revert', { id: 'x' }]];
  // Anônimo: o host recusa antes de chegar à rota.
  for (const [route, body] of routes) assert.equal((await call(route, body)).response.status, 401, route + ' exige autenticação');
  // Chave de comando local (a que abre o launcher sem parear): o host já a limita a poucas rotas; de qualquer forma, nunca chega aos dados.
  key = JSON.parse(readFileSync(join(data, 'pc-command.json'), 'utf8')).Key;
  for (const [route, body] of routes) { const result = await signed(route, body); assert.ok([401, 403].includes(result.response.status), route + ' recusa a chave de comando local (o host a limita a poucas rotas)'); assert.ok(!JSON.stringify(result.value).includes('C:\\'), 'a recusa não devolve caminho'); }
  // Chave da TV (pareada): a TV nunca navega pelo disco do PC.
  const code = (await call('/api/local-pairing', {})).value.code; key = (await call('/api/pair', { code })).value.key;
  for (const [route, body] of routes) assert.equal((await signed(route, body)).response.status, 403, route + ' recusa a chave da TV');
  assert.equal((await signed('/api/status')).response.status, 200, 'a chave da TV continua valendo para o resto');
  // Sessão da Central web (cookie sp-hub): vale só para /api/hub e algumas rotas, não para /api/files.
  const url = (await signed('/api/hub/open', {})).value.url, token = new URL(url).hash.slice(1);
  const session = await call('/hub-session', { token }, { Origin: base }); assert.equal(session.response.status, 200);
  const cookie = session.response.headers.get('set-cookie').split(';')[0];
  for (const [route, body] of routes) assert.equal((await call(route, body, { Cookie: cookie, Origin: base })).response.status, 401, route + ' recusa a sessão da Central web');
  // Cookie de janela inventado.
  for (const [route, body] of routes) assert.equal((await call(route, body, { Cookie: 'sp-desktop=inventado', Origin: base })).response.status, 401, route + ' recusa cookie inventado');
  // Nada foi gravado em dados do launcher por essas tentativas.
  assert.ok(!existsSync(join(data, 'library', 'file-browser.json')), 'recusas não gravam recentes');
  assert.ok(!existsSync(join(data, 'pc-settings-trial.json')), 'recusas não abrem teste de controle');
  console.log('PASS: rotas /api/files/* e /api/pc-settings/trial* recusam anônimo, chave de comando local, chave da TV, sessão da Central web e cookie inventado.');
} finally { if (child.exitCode === null) { const ended = once(child, 'exit'); child.kill(); await ended; } rmSync(data, { recursive: true, force: true }); }
