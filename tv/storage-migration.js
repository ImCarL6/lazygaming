/* Leva as chaves de armazenamento do navegador da versão anterior (LazyGaming) para os nomes atuais, uma única vez por chave,
   para a TV e a Central não perderem pareamento, link de recuperação, HDMI escolhido, identidade do Stream e ajustes.
   Regras: só copia se a chave nova ainda não existe; só apaga a antiga depois de conferir que a nova ficou igual; se as duas
   existem e diferem, nada é apagado (a nova manda). Idempotente e sem exceções para fora (o armazenamento pode estar
   indisponível). ES5 de propósito: roda na engine antiga da TV. Carregar antes de qualquer script que leia essas chaves. */
var SPStorageMigration = (function () {
  var LOCAL = [
    ['lazygaming', 'streemuplay'],
    ['lazygaming-recovery', 'streemuplay-recovery'],
    ['lazygaming-hdmi', 'streemuplay-hdmi'],
    ['lazygaming-diagnostic-queue', 'streemuplay-diagnostic-queue'],
    ['lg-stream-identity', 'sp-stream-identity'],
    ['lg-stream-settings', 'sp-stream-settings']
  ];
  var SESSION = [['lg-reopen', 'sp-reopen']];

  function move(storage, from, to) {
    try {
      var old = storage.getItem(from);
      if (old === null || old === undefined) return false;
      var current = storage.getItem(to);
      if (current === null || current === undefined) {
        storage.setItem(to, old);
        current = storage.getItem(to);
      }
      if (current !== old) return false;
      storage.removeItem(from);
      return true;
    } catch (_) { return false; }
  }
  function run(storage, pairs) {
    var moved = 0;
    if (!storage) return moved;
    for (var i = 0; i < pairs.length; i++) if (move(storage, pairs[i][0], pairs[i][1])) moved++;
    return moved;
  }
  function migrate(local, session) {
    var l, s;
    try { l = local === undefined ? window.localStorage : local; } catch (_) { l = null; }
    try { s = session === undefined ? window.sessionStorage : session; } catch (_) { s = null; }
    return { local: run(l, LOCAL), session: run(s, SESSION) };
  }
  var api = { migrate: migrate, local: LOCAL, session: SESSION };
  if (typeof window !== 'undefined') migrate();
  return api;
})();
