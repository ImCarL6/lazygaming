// Marca do produto: o nome que a pessoa lê é "Streemu Play" e vem de uma constante por camada.
// Lista explícita de arquivos convertidos (R1 do rebrand). Identificadores técnicos continuam StreemuPlay
// (namespaces, exe, LocalAppData, chave Run, id do Tizen, nomes de atalho no disco) e ficam fora desta checagem.
import assert from 'node:assert/strict';
import vm from 'node:vm';
import {readFileSync} from 'node:fs';
const read = f => readFileSync(f, 'utf8').replace(/^\uFEFF/, '');

// 1. As constantes das três camadas dizem o mesmo.
const ctx = {}; vm.createContext(ctx); vm.runInContext(read('tv/brand.js') + '\nthis.B = SPBrand;', ctx);
assert.equal(ctx.B.name, 'Streemu Play'); assert.equal(ctx.B.short, 'Play'); assert.equal(ctx.B.former, 'LazyGaming');
const cs = read('src/StreemuPlay.Host/Brand.cs');
assert.ok(cs.includes('Name = "Streemu Play"') && cs.includes('Short = "Play"'), 'Brand.cs diverge de tv/brand.js');
for (const f of ['scripts/Instalar-StreemuPlay.ps1', 'scripts/Desinstalar-StreemuPlay.ps1']) assert.ok(read(f).includes("$Brand = 'Streemu Play'"), f);
assert.ok(read('scripts/Recuperar-Conexao.ps1').includes("$taskBrand = 'Streemu Play'"));
for (const f of ['scripts/Iniciador-PC.cs', 'scripts/Iniciador-Recuperar-Conexao.cs']) assert.ok(read(f).includes('Marca = "Streemu Play"'), f);

// 2. Interface web (TV e Central): nenhum texto visível com o nome antigo; o brand.js é carregado antes dos outros scripts.
for (const f of ['tv/index.html', 'tv/hub.html']) {
  const html = read(f);
  assert.ok(!html.includes('StreemuPlay'), f + ' ainda mostra StreemuPlay');
  assert.ok(html.includes('<script src="brand.js"></script>'), f + ' não carrega brand.js');
}
assert.ok(read('tv/config.xml').includes('<name>Streemu Play</name>'));
// O id identifica o app na TV: o config.xml e o instalador precisam usar o mesmo, e o package tem 10 letras ou números.
const tizen = read('tv/config.xml').match(/<tizen:application id="([^"]+)" package="([^"]+)"/);
assert.equal(tizen?.[1], 'StreemuPly.StreemuPlay');
assert.match(tizen[2], /^[A-Za-z0-9]{10}$/);
assert.equal(tizen[1].split('.')[0], tizen[2]);
assert.ok(read('src/StreemuPlay.Host/TvInstaller.cs').includes(`AppId = "${tizen[1]}"`), 'o instalador usa outro id de app da TV');
assert.ok(read('tv/config.xml').includes('id="https://streemuplay.local/app"'));
for (const f of ['tv/app.js', 'tv/first-run.js', 'tv/hub.js', 'tv/stream.js']) {
  assert.ok(!read(f).includes('StreemuPlay'), f + ' ainda tem o nome antigo em texto');
}

// 3. C#: literais com o nome antigo só podem ser identificadores técnicos (lista explícita).
const technical = /^(StreemuPlay(\.Host|\.wgt|TV|Owner)?|StreemuPlay[ -](tray|desktop|feedback|file picker|game surface|Tizen)|StreemuPlay\.Host\.app\.ico|StreemuPlay\/.*|StreemuPlay integrado|StreemuPlay:.*|StreemuPly\.StreemuPlay|URL:StreemuPlay|Local\\StreemuPlay.*|StreemuPlay-.*|STREEMUPLAY.*)$/;
const visibleFiles = ['PcTray', 'PcHub', 'PcIntegration', 'TvInstaller', 'SamsungCertificates', 'HostStartup', 'Launcher', 'NativeDesktop',
  'LocalFilePicker', 'ControllerFeedback', 'Program'].map(n => `src/StreemuPlay.Host/${n}.cs`);
for (const f of visibleFiles) for (const m of read(f).matchAll(/"((?:[^"\\]|\\.)*)"/g)) {
  const s = m[1]; if (!s.includes('StreemuPlay')) continue; // "Streemu Play" (com espaço) é o nome visível correto
  assert.ok(technical.test(s) || s.endsWith('.lnk') || s.includes('StreemuPlay.Host.exe') || s.includes('StreemuPlay.wgt'), `${f}: texto visível com o nome antigo: ${s.slice(0, 80)}`);
}
// títulos de janela, bandeja e caixas de diálogo
for (const f of visibleFiles) assert.ok(!/(Text|Title)\s*=\s*"StreemuPlay(?! game surface)/.test(read(f)), f + ': título de janela com o nome antigo');
assert.ok(read('src/StreemuPlay.Host/PcTray.cs').includes('Brand.Name'));

// 4. Scripts de instalação, desinstalação, recuperação e iniciadores: nada de mensagem com o nome antigo.
const scripts = ['Atualizar-PC.ps1', 'Instalar-StreemuPlay.ps1', 'Desinstalar-StreemuPlay.ps1', 'Recuperar-Conexao.ps1', 'Iniciador-PC.cs', 'Iniciador-Recuperar-Conexao.cs'];
for (const n of scripts) {
  const text = read('scripts/' + n);
  for (const m of text.matchAll(/(["'])((?:(?!\1).)*StreemuPlay(?:(?!\1).)*)\1/g)) {
    const s = m[2];
    // tira os identificadores técnicos (arquivos, pastas, chaves, tarefa agendada) antes de procurar o nome antigo em texto
    const rest = s.replace(/StreemuPlay - Auxiliar/g, '').replace(/[\\/%:]StreemuPlay/g, '').replace(/StreemuPlay(?=[.\w\\/-])/g, '');
    assert.ok(s === 'StreemuPlay' || !rest.includes('StreemuPlay'),
      `scripts/${n}: texto visível com o nome antigo: ${s.slice(0, 90)}`);
  }
}
console.log('PASS: marca Streemu Play nos textos convertidos.');
