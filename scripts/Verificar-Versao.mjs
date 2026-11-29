import { readFileSync } from 'node:fs';
import { join } from 'node:path';

// Versao com fonte unica: o <Version> do csproj do host. O app da TV (tv/config.xml) tem a versao propria, que pode andar
// separada: divergir so gera aviso. Com --tag, a tag precisa ser exatamente v<versao do csproj> (esse sim bloqueia a release).
// Uso: node scripts/Verificar-Versao.mjs [--tag v1.2.3] [--root <pasta>]
const args = process.argv.slice(2);
// Opcao sem valor e erro: uma variavel vazia no shell pode sumir da linha de comando e pularia a conferencia.
const option = name => {
  const i = args.indexOf(name); if (i < 0) return undefined;
  const value = args[i + 1];
  if (value === undefined || value.startsWith('--')) { console.error(`ERRO: ${name} precisa de um valor.`); process.exit(1); }
  return value;
};
const root = option('--root') ?? process.cwd();
const tag = option('--tag');

export function projectVersion(text) {
  const m = /<Version>\s*(\d+\.\d+\.\d+)\s*<\/Version>/.exec(text);
  return m ? m[1] : null;
}
export function tvVersion(text) {
  const m = /<widget\b[^>]*\bversion="([^"]+)"/.exec(text);
  return m ? m[1] : null;
}

const csproj = projectVersion(readFileSync(join(root, 'src/StreemuPlay.Host/StreemuPlay.Host.csproj'), 'utf8'));
if (!csproj) { console.error('ERRO: <Version> x.y.z nao encontrado no csproj do host.'); process.exit(1); }
let tv = null;
try { tv = tvVersion(readFileSync(join(root, 'tv/config.xml'), 'utf8')); } catch { }
console.log(`Versao do PC (csproj): ${csproj}`);
if (tv && tv !== csproj) console.log(`AVISO: o app da TV (tv/config.xml) esta na ${tv}, diferente do PC (${csproj}). Nao bloqueia.`);
else if (tv) console.log(`App da TV (tv/config.xml): ${tv}`);
if (tag !== undefined) {
  if (tag !== `v${csproj}`) { console.error(`ERRO: a tag "${tag}" nao e v${csproj} (versao do csproj).`); process.exit(1); }
  console.log(`Tag confere: ${tag}`);
}
