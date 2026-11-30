/* Aba Biblioteca da Central do app (B1 a B9 do plano do controle): lista com busca e filtro, tela do jogo (nome, verificar, ocultar,
   fundo, correção do executável e do conteúdo). Só no launcher do PC, carregada sob demanda depois de central.js.
   Usa as mesmas rotas da Central web. Gravar nunca repete sozinho: se o tempo acabar, o estado é consultado antes (SPCentral.write). */
(function () {
  'use strict';
  var C = SPCentral, Ui = SPUi, make = C.make;
  var FILTERS = [{ id: 'all', label: 'Todos os jogos' }, { id: 'attention', label: 'Precisam de atenção' }, { id: 'local', label: 'Jogos locais' }, { id: 'hidden', label: 'Ocultos' }];
  function fold(text) { return String(text || '').toLocaleLowerCase('pt-BR'); }
  function trim(text, max) { text = String(text || ''); return text.length > max ? text.slice(0, max - 1).trim() + '…' : text; }
  function sourceName(metadata) {
    if (!metadata) return '';
    var name = metadata.source === 'steam' ? 'Steam' : metadata.source === 'local' ? 'Cadastro local' : 'Wikipédia / Wikidata', host = C.sourceHost(metadata.sourceUrl);
    return name + (host ? ' (' + host + ')' : '');
  }
  // A pasta mais próxima que ainda existe, para o navegador abrir perto do que o jogo tinha. Só lê; não grava nada.
  function nearest(path) {
    var tries = 0;
    function attempt(candidate) {
      if (!candidate || tries++ > 8) return Promise.resolve(null);
      return C.config.api('/api/files/list', { path: candidate, kind: 'folder' }).then(function () { return candidate; }, function () { return attempt(C.parent(candidate)); });
    }
    return attempt(path);
  }

  // ---- Corrigir instalação -----------------------------------------------------------------------------------------------
  // Só vale para cadastro local, como na Central web. As mudanças ficam pendentes até Salvar; voltar com mudança pergunta antes de descartar.
  function repair(id, focusKind, origin) {
    var game = C.findGame(id), entry = C.registration(id);
    if (!game || !entry) return Promise.resolve(false);
    var pending = { executable: null, contentPath: null };
    function dirty() { return pending.executable !== null || pending.contentPath !== null; }
    function exe() { return pending.executable !== null ? pending.executable : entry.executable || ''; }
    function content() { return pending.contentPath !== null ? pending.contentPath : entry.contentPath || ''; }
    var s = C.screen({ id: 'central-repair', title: 'Corrigir instalação', subtitle: game.name, className: 'ct-repair', origin: origin,
      onBack: function () {
        if (!dirty()) return true;
        Ui.confirm({ title: 'Descartar a correção?', message: 'O que você escolheu ainda não foi salvo e o jogo continua como estava.', confirmLabel: 'Descartar', cancelLabel: 'Continuar editando', danger: true }).then(function (discard) {
          if (discard) { pending = { executable: null, contentPath: null }; s.close(false); }
        });
        return false;
      } });
    var side = make('div', 'ct-side'), left = make('div', 'ct-col');
    s.body.appendChild(left); s.body.appendChild(side); s.body.classList.add('ct-two');
    var list = s.useList({ ariaLabel: 'Corrigir instalação', pageSize: 4, onPick: function (item) { act(item.id); } });
    left.appendChild(list.el);
    function eglantine() { return /eglantine\.exe$/i.test(exe()) || !!content(); }
    function paint() {
      var rowsOut = [{ id: 'exe', label: 'Executável do jogo', hint: C.leaf(exe()) || 'Escolher…' }];
      if (eglantine()) { rowsOut.push({ id: 'content', label: 'Conteúdo do Eglantine', hint: content() ? C.leaf(content()) : 'Nenhum' }); if (content()) rowsOut.push({ id: 'clear', label: 'Remover o conteúdo', hint: '' }); }
      rowsOut.push({ id: 'save', label: 'Salvar correção', hint: dirty() ? 'Há mudanças' : 'Escolha algo para corrigir', disabled: !dirty() });
      list.setItems(rowsOut);
      side.textContent = '';
      var dl = make('dl', 'ct-facts');
      function fact(name, value) { if (value) { dl.appendChild(make('dt', '', name)); dl.appendChild(make('dd', '', value)); } }
      fact('Executável atual', entry.executable); if (pending.executable !== null) fact('Executável novo', pending.executable);
      if (entry.contentPath || pending.contentPath !== null) { fact('Conteúdo atual', entry.contentPath || 'Nenhum'); if (pending.contentPath !== null) fact('Conteúdo novo', pending.contentPath || 'Nenhum'); }
      if (!game.available && entry.reason) fact('Motivo do aviso', entry.reason);
      side.appendChild(dl); side.appendChild(make('p', 'ct-note', 'O nome, a ficha e as imagens do jogo continuam como estão. Nenhum arquivo é aberto.'));
    }
    function choosePath(kind) {
      var current = kind === 'executable' ? exe() : content(), from = C.parent(current) || entry.folder;
      s.say('Abrindo o navegador de arquivos…');
      return nearest(from).then(function (start) {
        s.say('');
        return C.config.pickPath({ kind: kind, title: kind === 'executable' ? 'Escolher o executável de ' + game.name : 'Escolher o conteúdo de ' + game.name, start: start || undefined, origin: Ui.config.current() });
      }).then(function (path) {
        if (!path || s.closed) { list.focus(); return; }
        if (kind === 'executable') {
          return Ui.confirm({ title: 'Usar este executável?', message: 'Arquivo: ' + C.leaf(path) + '\nPasta: ' + (C.parent(path) || path) + '\nNada será aberto agora.', confirmLabel: 'Usar este' }).then(function (ok) {
            if (ok && !s.closed) { pending.executable = C.sameFile(path, entry.executable) ? null : path; paint(); list.select('save', true); s.say(pending.executable === null ? 'É o mesmo executável de antes.' : 'Escolhido. Confira e salve a correção.'); } else list.focus();
          });
        }
        pending.contentPath = C.sameFile(path, entry.contentPath) ? null : path; paint(); list.select('save', true); s.say('Escolhido. Confira e salve a correção.');
      }, function (error) { s.say(error && error.message ? error.message : 'Não foi possível abrir o navegador de arquivos.', true); });
    }
    function save() {
      if (!dirty()) return;
      var newExe = exe(), newContent = content();
      Ui.confirm({ title: 'Salvar a correção?', message: 'Executável atual: ' + (entry.executable || '—') + '\nExecutável novo: ' + newExe + (entry.contentPath || newContent ? '\nConteúdo novo: ' + (newContent || 'Nenhum') : '') + '\nO nome e a ficha do jogo são mantidos.', confirmLabel: 'Salvar' }).then(function (ok) {
        if (!ok || s.closed) { list.focus(); return; }
        s.work(function () {
          return C.write('/api/hub/repair', { id: id, executable: newExe, contentPath: newContent }, function (state) { var r = C.registration(id, state); return !!r && C.sameFile(r.executable, newExe); })
            .then(C.settle).then(function () { pending = { executable: null, contentPath: null }; C.afterChange(); s.close(true); });
        }, 'Salvando a correção e conferindo a biblioteca…');
      });
    }
    function act(itemId) {
      if (itemId === 'exe') choosePath('executable');
      else if (itemId === 'content') choosePath('content');
      else if (itemId === 'clear') { pending.contentPath = entry.contentPath ? '' : null; paint(); list.select('save', true); }
      else if (itemId === 'save') save();
    }
    s.actions([{ pad: 'confirm', label: 'Escolher', onClick: function () { var item = list.selected(); if (item) act(item.id); } }, { pad: 'back', label: 'Voltar', onClick: function () { s.back(); } }]);
    paint(); list.select(focusKind === 'content' && eglantine() ? 'content' : 'exe', true);
    return s.done.then(function (saved) { return saved === true; });
  }

  // ---- Tela do jogo ----------------------------------------------------------------------------------------------------
  function openGame(id, origin) {
    var game = C.findGame(id);
    if (!game) return Promise.resolve(false);
    var names = { custom: null, original: null, title: null }, changed = false;
    var s = C.screen({ id: 'central-game', title: game.name, subtitle: C.statusOf(game) + ' · ' + game.origin, className: 'ct-game', origin: origin });
    var left = make('div', 'ct-col'), side = make('div', 'ct-side');
    s.body.appendChild(left); s.body.appendChild(side); s.body.classList.add('ct-two');
    var list = s.useList({ ariaLabel: 'Opções do jogo', pageSize: 4, onPick: function (item) { act(item.id); } });
    left.appendChild(list.el);
    var unsubscribe = C.subscribe(function () { if (!s.closed) paint(); });
    s.done.then(function () { unsubscribe(); if (changed) C.afterChange(); });

    function current() { return C.findGame(id); }
    function paintInfo(g) {
      side.textContent = '';
      var backdrop = C.safeImage(g.backdrop, 'art'); if (backdrop) { backdrop.className = 'ct-backdrop'; side.appendChild(backdrop); }
      var dl = make('dl', 'ct-facts');
      function fact(name, value) { if (value) { dl.appendChild(make('dt', '', name)); dl.appendChild(make('dd', '', value)); } }
      var entry = C.registration(id), metadata = g.metadata;
      fact('Situação', g.available ? (g.enabled ? 'Disponível na biblioteca.' : 'Oculto no launcher.') : (entry && entry.reason) || g.reason || 'Instalação indisponível. Confira a pasta e o executável.');
      fact('Pasta', g.folder); fact('Executável', g.executable); fact('Conteúdo', g.contentPath);
      if (metadata) { fact('Ficha', [metadata.title, metadata.year, (metadata.developers || []).join(', '), (metadata.genres || []).join(' · ')].filter(Boolean).join(' · ')); fact('Fonte da ficha', sourceName(metadata)); fact('Descrição', trim(metadata.description, 420)); }
      fact('Fundo escolhido', g.wallpaper ? C.wallpaperCaption(g.wallpaper) : '');
      if (g.wallpaper) { fact('Imagem', g.wallpaper.title); fact('Fonte da imagem', C.sourceHost(g.wallpaper.sourceUrl)); }
      side.appendChild(dl);
    }
    function paint() {
      var g = current();
      if (!g) { s.say('Este jogo saiu da biblioteca.'); s.close(false); return; }
      var entry = C.registration(id), inLib = C.inLibrary(id), canName = g.enabled && inLib, canWall = inLib;
      s.title.textContent = g.name; s.sub.textContent = C.statusOf(g) + ' · ' + g.origin;
      var rowsOut = [
        { id: 'name', label: 'Nome na biblioteca', hint: canName ? g.name : 'Mostre o jogo para renomear', disabled: !canName }];
      if (names.custom && canName) rowsOut.push({ id: 'restoreName', label: 'Restaurar o nome original', hint: names.original || '' });
      rowsOut.push({ id: 'check', label: 'Verificar instalação', hint: 'Nenhum jogo é aberto' },
        { id: 'toggle', label: g.enabled ? 'Ocultar do launcher' : 'Mostrar no launcher', hint: inLib ? '' : 'Corrija a instalação primeiro', disabled: !inLib },
        { id: 'wallpaper', label: 'Escolher fundo', hint: g.wallpaper ? 'Fundo escolhido' : 'Automático', disabled: !canWall });
      if (g.wallpaper) rowsOut.push({ id: 'resetWallpaper', label: 'Restaurar o fundo automático', hint: '' });
      if (entry) {
        rowsOut.push({ id: 'repairExe', label: 'Corrigir executável', hint: g.available ? C.leaf(entry.executable) : 'Precisa de atenção' });
        if (entry.contentPath || /eglantine\.exe$/i.test(entry.executable || '')) rowsOut.push({ id: 'repairContent', label: 'Corrigir conteúdo', hint: entry.contentPath ? C.leaf(entry.contentPath) : 'Nenhum' });
      }
      list.setItems(rowsOut); paintInfo(g);
    }
    function loadNames() {
      if (!current() || !current().enabled || !C.inLibrary(id)) { names.custom = null; return Promise.resolve(); }
      return C.call('/api/games/' + encodeURIComponent(id) + '/settings').then(function (details) {
        names.custom = details.customName || null; names.original = details.originalName || null; names.title = details.metadata && details.metadata.title || null; if (!s.closed) paint();
      }, function () { });
    }
    function done(text) { changed = true; C.afterChange(); if (text) s.say(text); }

    function rename() {
      var g = current(), suggestions = [names.original, names.title].filter(function (n, i, all) { return n && n !== g.name && all.indexOf(n) === i; });
      return C.config.keyboard.open({ title: 'Nome na biblioteca', value: g.name, mode: 'text', maxLength: 120, suggestions: suggestions, origin: Ui.config.current(),
        validate: function (text) { return text.trim() ? '' : 'Escreva um nome para o jogo.'; } }).then(function (text) {
        if (text === null || text === undefined || s.closed) return;
        text = text.trim(); if (text === g.name) return;
        return s.work(function () {
          return C.write('/api/games/' + encodeURIComponent(id) + '/settings', { name: text }, function (state) { var now = C.findGame(id, state); return !!now && now.name === text; })
            .then(C.settle).then(loadNames).then(function () { done('Nome salvo.'); list.select('name', true); });
        }, 'Salvando o nome…');
      });
    }
    function restoreName() {
      return s.work(function () {
        var before = current().name;
        return C.write('/api/games/' + encodeURIComponent(id) + '/settings', { name: null }, function (state) { var now = C.findGame(id, state); return !!now && now.name !== before; })
          .then(C.settle).then(loadNames).then(function () { done('Nome restaurado.'); list.select('name', true); });
      }, 'Restaurando o nome…');
    }
    function check() {
      return s.work(function () {
        return C.write('/api/hub/scan', {}, null).then(C.settle).then(function () {
          var now = current(); done(now && now.available ? 'Executável encontrado. Nenhum jogo foi aberto.' : 'Instalação indisponível. Confira o caminho ao lado.');
        });
      }, 'Procurando jogos…');
    }
    function toggle() {
      var want = !current().enabled;
      return s.work(function () {
        return C.write('/api/hub/games/' + encodeURIComponent(id) + '/enabled', { enabled: want }, function (state) { var now = C.findGame(id, state); return !!now && now.enabled === want; })
          .then(C.settle).then(function () { return loadNames(); }).then(function () { done(want ? 'O jogo voltou ao launcher.' : 'O jogo foi ocultado do launcher.'); });
      }, want ? 'Mostrando o jogo…' : 'Ocultando o jogo…');
    }
    function wallpaper() {
      var g = current();
      return C.pickWallpaper({ gameId: id, query: (g.metadata && g.metadata.title) || g.name, title: 'Fundo de ' + g.name, origin: Ui.config.current() }).then(function (item) {
        if (!item || s.closed) return;
        return s.work(function () {
          return C.write('/api/hub/games/' + encodeURIComponent(id) + '/wallpaper', { wallpaperId: item.id }, function (state) { var now = C.findGame(id, state); return !!now && !!now.wallpaper && now.wallpaper.id === item.id; })
            .then(C.settle).then(function () { done('Fundo atualizado.'); list.select('wallpaper', true); });
        }, 'Baixando e salvando o fundo…');
      });
    }
    function resetWallpaper() {
      Ui.confirm({ title: 'Restaurar o fundo automático?', message: 'A imagem escolhida deixa de ser usada neste jogo. Você pode escolher outra depois.', confirmLabel: 'Restaurar' }).then(function (ok) {
        if (!ok || s.closed) { list.focus(); return; }
        s.work(function () {
          return C.write('/api/hub/games/' + encodeURIComponent(id) + '/wallpaper', { wallpaperId: null }, function (state) { var now = C.findGame(id, state); return !!now && !now.wallpaper; })
            .then(C.settle).then(function () { done('Fundo automático restaurado.'); list.select('wallpaper', true); });
        }, 'Restaurando o fundo…');
      });
    }
    function fix(kind) {
      return repair(id, kind, Ui.config.current()).then(function (saved) {
        if (s.closed) return;
        if (saved) { changed = true; paint(); s.say('Instalação atualizada. Nome e ficha preservados.'); }
        list.select(kind === 'content' ? 'repairContent' : 'repairExe', true);
      });
    }
    function act(itemId) {
      if (itemId === 'name') rename();
      else if (itemId === 'restoreName') restoreName();
      else if (itemId === 'check') check();
      else if (itemId === 'toggle') toggle();
      else if (itemId === 'wallpaper') wallpaper();
      else if (itemId === 'resetWallpaper') resetWallpaper();
      else if (itemId === 'repairExe') fix('executable');
      else if (itemId === 'repairContent') fix('content');
    }
    s.actions([{ pad: 'confirm', label: 'Escolher', onClick: function () { var item = list.selected(); if (item) act(item.id); } }, { pad: 'back', label: 'Voltar', onClick: function () { s.back(); } }]);
    paint();
    // Cadastro com aviso abre já no conserto; os outros, no primeiro item disponível.
    var firstFocus = !game.available && C.registration(id) ? 'repairExe' : null;
    if (firstFocus) list.select(firstFocus, true); else list.focus();
    loadNames();
    return s.done;
  }

  // ---- Avisos da busca em linguagem simples -------------------------------------------------------------------------------
  // O servidor manda "<nome>: componente/aplicativo fora da biblioteca de jogos". Na tela isso vira uma linha só ("N itens ignorados"),
  // e a lista em português corrente só abre quando a pessoa confirma.
  var IGNORED = /^(.*): componente\/aplicativo fora da biblioteca de jogos\s*$/;
  function plainNotes(notes) {
    var names = [], others = [], lines = [];
    (notes || []).forEach(function (note) { var m = IGNORED.exec(String(note)); if (m) names.push(m[1].trim()); else others.push(String(note)); });
    if (names.length) {
      lines.push('A busca achou estes itens, mas eles não são jogos (são componentes ou aplicativos, como o que a Steam instala para os jogos funcionarem). Por isso ficaram fora da biblioteca:');
      names.forEach(function (name) { lines.push('• ' + name); });
    }
    others.forEach(function (text) { lines.push(text); });
    lines.push('Nada foi apagado nem mudou no PC. Se um deles for um jogo de verdade, use Adicionar jogo para cadastrar.');
    return lines;
  }
  function ignoredScreen(notes, origin) {
    var t = C.screen({ id: 'central-ignored', title: 'Itens ignorados na busca', subtitle: '', small: true, origin: origin,
      handleKey: function (event) {
        var k = event.keyCode, step = k === 38 ? -60 : k === 40 ? 60 : k === 1003 ? -240 : k === 1004 ? 240 : 0;
        if (!step) return false;
        t.body.scrollTop = Math.max(0, (t.body.scrollTop || 0) + step); return true;
      } });
    var box = make('div', 'ct-text'); box.setAttribute('data-scroll', ''); box.tabIndex = -1;
    plainNotes(notes).forEach(function (line) { box.appendChild(make('p', '', line)); });
    t.body.appendChild(box);
    t.actions([{ pad: 'dpad', label: 'Rolar', onClick: function () { } }, { pad: 'back', label: 'Voltar', onClick: function () { t.back(); } }]);
    return t.done;
  }

  // ---- Aba Biblioteca -------------------------------------------------------------------------------------------------------
  // Três blocos, cada um com a sua lista: ferramentas (linha de botões), jogos e o aviso dos itens ignorados. ◀ ▶ andam nas ferramentas,
  // ▲ ▼ passam de um bloco ao outro; só um bloco tem o foco por vez.
  function initial(name) { var letter = String(name || '?').replace(/^[^A-Za-z0-9À-ɏ]+/, '').charAt(0); return (letter || '?').toLocaleUpperCase('pt-BR'); }
  function plural(n, one, many) { return n + ' ' + (n === 1 ? one : many); }
  C.register({ id: 'library', label: 'Biblioteca', title: 'Biblioteca de jogos', create: function (ctx) {
    var shell = ctx.screen, query = '', filter = 'all', zone = 'games';
    var el = make('div', 'ct-library'), count = make('p', 'ct-count'), tools = make('div', 'ct-tools'), ignored = make('div', 'ct-ignored');
    function pick(item) { C.sound('confirm'); act(item.id); }
    var toolList = Ui.list({ ariaLabel: 'Ferramentas da biblioteca', pageSize: 3, onMove: function () { C.sound('move'); }, onPick: pick });
    var gameList = Ui.list({ ariaLabel: 'Jogos da biblioteca', pageSize: 6, onMove: function () { C.sound('move'); }, onPick: pick });
    var noteList = Ui.list({ ariaLabel: 'Avisos da busca', pageSize: 1, onMove: function () { C.sound('move'); }, onPick: pick });
    toolList.el.classList.add('ct-tool-list'); gameList.el.classList.add('ct-game-list'); noteList.el.classList.add('ct-note-list');
    tools.appendChild(toolList.el); ignored.appendChild(noteList.el);
    el.appendChild(count); el.appendChild(tools); el.appendChild(gameList.el); el.appendChild(ignored);
    var lists = { tools: toolList, games: gameList, notes: noteList };

    function filterLabel() { return FILTERS.filter(function (f) { return f.id === filter; })[0].label; }
    function visible() {
      var q = fold(query);
      return C.rows().filter(function (g) {
        return fold(g.name).indexOf(q) !== -1 && (filter !== 'attention' || !g.available) && (filter !== 'local' || g.origin !== 'Steam') && (filter !== 'hidden' || !g.enabled);
      });
    }
    function usable(list) { return list.items().some(function (item) { return !item.disabled; }); }
    function has(list, id) { return list.items().some(function (item) { return item.id === id; }); }
    // Só a lista da vez guarda o foco: as outras ficam com `focused` desligado para que repintar não puxe o foco para elas.
    function focusZone(next, id) {
      if (next === 'notes' && !usable(noteList)) next = 'games';
      if (next === 'games' && !usable(gameList)) next = 'tools';
      zone = next;
      Object.keys(lists).forEach(function (name) { if (name !== next) lists[name].focused = false; });
      if (id !== undefined && has(lists[next], id)) lists[next].select(id, true); else lists[next].focus();
    }
    function badge(text, kind) { return make('span', 'ct-badge' + (kind ? ' ' + kind : ''), text); }
    // Capa (ou a inicial do nome em fundo degradê), nome, origem discreta e estado colorido. Refaz o botão: a lista só sabe de rótulo e dica.
    function decorateGame(button, g) {
      var label = button.querySelector('.ui-option-label'), thumb = make('span', 'ct-thumb'), badges = make('span', 'ct-badges');
      thumb.appendChild(make('b', 'ct-initial', initial(g.name)));
      var image = C.safeImage(g.cover, 'art'); if (image) thumb.appendChild(image);
      badges.appendChild(badge(g.origin || 'Cadastro local', 'origin'));
      if (!g.available) badges.appendChild(badge('Precisa de atenção', 'warn')); else if (!g.enabled) badges.appendChild(badge('Oculto', 'muted'));
      button.textContent = ''; button.appendChild(thumb); button.appendChild(label); button.appendChild(badges);
    }
    // Buscar e Buscar instalados mostram o botão do controle que faz o mesmo atalho.
    function decorateTool(button, id) {
      if (id === 'ctl:filter') return;
      var key = make('span', 'ct-key'); key.setAttribute('data-pad', id === 'ctl:scan' ? 'action1' : 'menu');
      button.appendChild(key);
    }
    function paint() {
      var state = C.snapshot(); if (!state) return;
      var games = visible(), all = C.rows(), attention = all.filter(function (g) { return !g.available; }).length, notes = state.notes || [];
      var flags = { tools: toolList.focused, games: gameList.focused, notes: noteList.focused };
      // Com outra tela por cima (jogo, filtro), repintar não pode puxar o foco para cá.
      var covered = Ui.depth() > 1; if (covered) Object.keys(lists).forEach(function (name) { lists[name].focused = false; });
      toolList.setItems([
        { id: 'ctl:search', label: 'Buscar jogo', hint: query ? '“' + query + '”' : 'Digite o nome' },
        { id: 'ctl:filter', label: 'Mostrar', hint: filterLabel() },
        { id: 'ctl:scan', label: 'Buscar jogos instalados', hint: state.lastScan ? 'Última busca: ' + C.formatTime(state.lastScan) : 'Ainda não realizada' }]);
      var items = games.map(function (g) { return { id: 'g:' + g.id, label: g.name }; });
      if (!items.length) items.push({ id: 'none', label: all.length ? 'Nenhum jogo com esse filtro.' : 'Nenhum jogo na biblioteca ainda.', disabled: true });
      gameList.setItems(items);
      noteList.setItems(notes.length ? [{ id: 'notes', label: plural(notes.length, 'item ignorado', 'itens ignorados'), hint: 'Ver quais' }] : []);
      ignored.hidden = !notes.length;
      Array.prototype.forEach.call(toolList.el.querySelectorAll('button'), function (b) { decorateTool(b, b.getAttribute('data-item')); });
      Array.prototype.forEach.call(gameList.el.querySelectorAll('button'), function (b) {
        var id = b.getAttribute('data-item'); if (id.indexOf('g:') !== 0) return;
        var g = C.findGame(id.slice(2)); if (g) decorateGame(b, g);
      });
      count.textContent = plural(games.length, 'jogo', 'jogos') + (games.length !== all.length ? ' de ' + all.length : '') + (attention ? ' · ' + (attention === 1 ? '1 precisa de atenção' : attention + ' precisam de atenção') : '');
      Ui.config.glyphs();
      Object.keys(lists).forEach(function (name) { lists[name].focused = flags[name] && !covered && name === zone; });
      if (!usable(noteList) && zone === 'notes') zone = 'games';
    }
    function askSearch() {
      var picked = null;
      C.config.keyboard.open({ title: 'Buscar jogo', value: query, mode: 'search', maxLength: 120, minSearch: 1, searchDelay: 100, origin: Ui.config.current(),
        resultsNote: 'Escolha um jogo para abrir, ou confirme para filtrar a lista.', emptyNote: 'Nenhum jogo com esse nome.', doneLabel: 'Filtrar',
        search: function (text) { var q = fold(text); return C.rows().filter(function (g) { return fold(g.name).indexOf(q) !== -1; }).slice(0, 8).map(function (g) { return { label: g.name, id: g.id }; }); },
        onPick: function (match) { picked = match.id; } }).then(function (text) {
        if (picked) { openFrom(picked); return; }
        if (text !== null && text !== undefined) { query = text.trim(); paint(); }
        focusZone('tools', 'ctl:search');
      });
    }
    function askFilter() {
      C.choose({ title: 'Mostrar jogos', options: FILTERS.map(function (f) { return { id: f.id, label: f.label, checked: f.id === filter }; }), selected: filter, origin: Ui.config.current() }).then(function (id) {
        if (id) { filter = id; paint(); }
        focusZone('tools', 'ctl:filter');
      });
    }
    function scan() {
      shell.work(function () {
        return C.write('/api/hub/scan', {}, null).then(C.settle).then(function (state) {
          C.afterChange(); shell.say('Busca concluída. ' + (state.games || []).filter(function (g) { return g.enabled; }).length + ' jogos na biblioteca.');
        });
      }, 'Buscando jogos instalados…');
    }
    function openFrom(gameId) {
      openGame(gameId, Ui.config.current()).then(function () {
        if (shell.closed) return;
        paint(); focusZone('games', 'g:' + gameId);
      });
    }
    function act(id) {
      if (id === 'ctl:search') askSearch();
      else if (id === 'ctl:filter') askFilter();
      else if (id === 'ctl:scan') scan();
      else if (id === 'notes') ignoredScreen((C.snapshot() || {}).notes, Ui.config.current()).then(function () { if (!shell.closed) focusZone('notes'); });
      else if (String(id).indexOf('g:') === 0) openFrom(String(id).slice(2));
    }
    function enabledIds(list) { return list.items().filter(function (item) { return !item.disabled; }).map(function (item) { return item.id; }); }
    function selectedId(list) { var item = list.selected(); return item ? item.id : null; }
    return {
      el: el, focus: function () { paint(); focusZone(zone); }, refresh: paint, onShow: paint,
      handleKey: function (event) {
        var k = event.keyCode;
        if (k === 1002) { if (!event.repeat) { C.sound('confirm'); scan(); } return true; }
        if (k === 1007) { if (!event.repeat) { C.sound('confirm'); askSearch(); } return true; }
        if (zone === 'tools') {
          if (k === 37) return toolList.move(-1);
          if (k === 39) return toolList.move(1);
          if (k === 38) return true;
          if (k === 40) { if (usable(gameList)) focusZone('games'); else if (usable(noteList)) focusZone('notes'); return true; }
          return toolList.handleKey(event);
        }
        if (zone === 'notes') {
          if (k === 38) { focusZone('games'); return true; }
          if (k === 40 || k === 37 || k === 39) return true;
          return noteList.handleKey(event);
        }
        // Jogos: ▲ no primeiro volta às ferramentas, ▼ no último vai ao aviso dos itens ignorados.
        var ids = enabledIds(gameList), at = selectedId(gameList);
        if (k === 38 && at === ids[0]) { focusZone('tools'); return true; }
        if (k === 40 && at === ids[ids.length - 1]) { if (usable(noteList)) focusZone('notes'); return true; }
        if (k === 37 || k === 39) return true;
        return gameList.handleKey(event);
      },
      footer: function () { return [{ pad: 'confirm', label: 'Abrir', onClick: function () { var item = lists[zone].selected(); if (item) { C.sound('confirm'); act(item.id); } } }]; },
      dirty: function () { return false; }
    };
  } });

  C.openGame = openGame; C.repairGame = repair;
}());
