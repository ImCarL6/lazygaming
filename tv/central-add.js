/* Aba Adicionar jogo da Central do app (A1 a A11 do plano do controle): formulário em linhas, ficha do catálogo, capa, fundo,
   detalhes e importação de ficha. Só no launcher do PC, carregada sob demanda depois de central.js e central-gallery.js.
   Mesma rota e mesmo corpo do cadastro da Central web (/api/hub/import). Nenhum arquivo do jogo é aberto aqui. */
(function () {
  'use strict';
  var C = SPCentral, Ui = SPUi, make = C.make;
  var GENERIC = /^(game|games|launcher|start|play|main|run|app|bin|binaries|x64|x86|win64|win32|windows|release|shipping)$/i;
  var LISTS = [{ id: 'platforms', label: 'Plataformas' }, { id: 'developers', label: 'Desenvolvedores' }, { id: 'publishers', label: 'Editoras' }, { id: 'genres', label: 'Gêneros' }];

  function blank() { return { executable: '', contentPath: '', title: '', nameEdited: false, sheet: null, cover: '', backdrop: '', wallpaper: null, description: '', year: '', platforms: [], developers: [], publishers: [], genres: [] }; }
  function trim(text, max) { text = String(text || ''); return text.length > max ? text.slice(0, max - 1).trim() + '…' : text; }
  // Sugestão de nome a partir do arquivo: sem .exe, "_" vira espaço; se o nome for genérico, usa a pasta (pulando bin, x64...).
  function suggestName(path) {
    var parts = String(path || '').split('\\').filter(Boolean); if (!parts.length) return '';
    function clean(text) { return text.replace(/\.exe$/i, '').replace(/[_]+/g, ' ').replace(/\s+/g, ' ').trim(); }
    var name = clean(parts[parts.length - 1]);
    if (name && !GENERIC.test(name)) return name;
    for (var i = parts.length - 2; i >= 1; i--) { var folder = clean(parts[i]); if (folder && !GENERIC.test(folder)) return folder; }
    return name;
  }
  function filled(d) {
    return !!(d.executable || d.contentPath || d.title || d.sheet || d.cover || d.backdrop || d.wallpaper || d.description || d.year || LISTS.some(function (l) { return d[l.id].length; }));
  }

  // ---- Ficha do catálogo ----------------------------------------------------------------------------------------------------
  // Devolve { sheet } (ficha escolhida e detalhada), { none: true } (cadastro sem ficha) ou null (voltou).
  function pickSheet(query, origin) {
    var matches = [], text = String(query || '').trim();
    var s = C.screen({ id: 'central-sheet', title: 'Ficha do jogo', subtitle: 'Capa, descrição e fundo vêm de fontes públicas. Escolher uma ficha é opcional.', className: 'ct-sheet', origin: origin });
    var left = make('div', 'ct-col'), side = make('div', 'ct-side');
    s.body.appendChild(left); s.body.appendChild(side); s.body.classList.add('ct-two');
    // Ao mover o foco, o painel da direita acompanha a ficha em foco.
    var list = s.useList({ ariaLabel: 'Fichas encontradas', pageSize: 5, onPick: function (item) { act(item.id); },
      onMove: function (item) { C.sound('move'); paintSide(item && /^m\d+$/.test(item.id) ? matches[Number(item.id.slice(1))] || null : null); } });
    left.appendChild(list.el);
    function paintSide(entry) {
      side.textContent = '';
      if (!entry) { side.appendChild(make('p', 'ct-note', 'Escolha uma ficha para ver a capa, a descrição e a fonte.')); return; }
      var m = entry.metadata, backdrop = C.safeImage(entry.backdrop, 'catalog'), cover = C.safeImage(entry.cover, 'catalog');
      if (backdrop) { backdrop.className = 'ct-backdrop'; side.appendChild(backdrop); }
      if (cover) { cover.className = 'ct-cover'; side.appendChild(cover); }
      var dl = make('dl', 'ct-facts');
      function fact(name, value) { if (value) { dl.appendChild(make('dt', '', name)); dl.appendChild(make('dd', '', value)); } }
      fact('Título', m.title); fact('Ano', m.year ? String(m.year) : ''); fact('Plataformas', (m.platforms || []).join(' · '));
      fact('Desenvolvedores', (m.developers || []).join(', ')); fact('Descrição', trim(m.description, 360));
      fact('Fonte', (m.source === 'steam' ? 'Steam' : 'Wikipédia / Wikidata') + (C.sourceHost(m.sourceUrl) ? ' (' + C.sourceHost(m.sourceUrl) + ')' : ''));
      side.appendChild(dl);
    }
    function paint() {
      var rowsOut = matches.map(function (entry, i) {
        var m = entry.metadata; return { id: 'm' + i, label: m.title + (m.year ? ' (' + m.year + ')' : ''), hint: (m.platforms || []).join(' · ') || 'Plataforma não informada' };
      });
      rowsOut.push({ id: 'other', label: 'Buscar com outro nome', hint: text }, { id: 'none', label: 'Sem ficha', hint: 'Cadastro manual' });
      list.setItems(rowsOut);
    }
    function search() {
      if (text.length < 2) { s.say('Digite pelo menos duas letras do nome do jogo.'); matches = []; paint(); paintSide(null); return Promise.resolve(); }
      return s.work(function () {
        return C.call('/api/hub/catalog/search?query=' + encodeURIComponent(text)).then(function (result) {
          if (s.closed) return;
          matches = result.matches || []; paint(); paintSide(matches[0] || null);
          s.say([matches.length ? (matches.length === 1 ? '1 ficha' : matches.length + ' fichas') + '. Escolha uma ou use "Sem ficha".' : 'Nenhuma ficha encontrada. Tente outro nome ou use "Sem ficha".'].concat(result.warnings || [], result.cached ? ['Resultados guardados neste PC.'] : []).join(' '));
          if (matches.length) list.select('m0', true); else list.select('other', true);
        });
      }, 'Buscando fichas…');
    }
    function ask() {
      return C.config.keyboard.open({ title: 'Buscar ficha', value: text, mode: 'search', maxLength: 120, origin: Ui.config.current() }).then(function (value) {
        if (value === null || value === undefined || s.closed) { list.focus(); return; }
        text = value.trim(); paint(); return search();
      });
    }
    function act(id) {
      if (id === 'other') ask();
      else if (id === 'none') s.close({ none: true });
      else if (/^m\d+$/.test(id)) {
        var entry = matches[Number(id.slice(1))]; if (!entry) return;
        s.work(function () {
          return C.call('/api/hub/catalog/details?id=' + encodeURIComponent(entry.id)).then(function (detailed) { if (!s.closed) s.close({ sheet: detailed }); });
        }, 'Carregando informações e imagens…');
      }
    }
    s.actions([{ pad: 'confirm', label: 'Escolher', onClick: function () { var item = list.selected(); if (item) act(item.id); } }, { pad: 'back', label: 'Voltar', onClick: function () { s.back(); } }]);
    paint(); paintSide(null); list.focus(); search();
    return s.done;
  }

  // ---- Mais detalhes ------------------------------------------------------------------------------------------------------------
  function details(draft, origin) {
    var s = C.screen({ id: 'central-details', title: 'Mais detalhes', subtitle: 'Tudo aqui é opcional. Quadrado limpa o campo em foco.', origin: origin, small: true,
      handleKey: function (event) { if (event.keyCode === 1002) { if (!event.repeat) clear(); return true; } return false; } });
    var list = s.useList({ ariaLabel: 'Mais detalhes', pageSize: 6, onPick: function (item) { edit(item.id); } });
    function hasContent() { return /eglantine\.exe$/i.test(draft.executable || '') || !!draft.contentPath; }
    function paint() {
      var rowsOut = [{ id: 'description', label: 'Descrição', hint: draft.description ? trim(draft.description, 60) : 'Vazia' },
        { id: 'year', label: 'Ano', hint: draft.year || 'Vazio' }];
      LISTS.forEach(function (l) { rowsOut.push({ id: l.id, label: l.label, hint: draft[l.id].length ? draft[l.id].length + (draft[l.id].length === 1 ? ' item' : ' itens') : 'Vazio' }); });
      if (hasContent()) rowsOut.push({ id: 'content', label: 'Conteúdo do Eglantine', hint: draft.contentPath ? C.leaf(draft.contentPath) : 'Nenhum' });
      list.setItems(rowsOut);
    }
    function edit(id) {
      var done = function () { paint(); list.select(id, true); };
      if (id === 'description') return C.config.keyboard.open({ title: 'Descrição', value: draft.description, mode: 'multiline', maxLength: 4000, origin: Ui.config.current() }).then(function (t) { if (t !== null && t !== undefined) draft.description = t.trim(); done(); });
      if (id === 'year') return C.config.keyboard.open({ title: 'Ano de lançamento', value: draft.year, mode: 'number', maxLength: 4, min: 1900, max: 2199, origin: Ui.config.current() }).then(function (t) { if (t !== null && t !== undefined) draft.year = String(t).trim(); done(); });
      if (id === 'content') return C.config.pickPath({ kind: 'content', title: 'Escolher o conteúdo do jogo', start: C.parent(draft.executable) || undefined, origin: Ui.config.current() }).then(function (p) { if (p) draft.contentPath = p; done(); }, function (e) { s.say(e && e.message ? e.message : 'Não foi possível abrir o navegador de arquivos.', true); });
      var spec = LISTS.filter(function (l) { return l.id === id; })[0];
      if (spec) return C.editItems({ title: spec.label, items: draft[id], origin: Ui.config.current() }).then(function (items) { draft[id] = items; done(); });
    }
    function clear() {
      var item = list.selected(); if (!item) return;
      if (item.id === 'description') draft.description = ''; else if (item.id === 'year') draft.year = ''; else if (item.id === 'content') draft.contentPath = ''; else if (draft[item.id] && draft[item.id].length !== undefined) draft[item.id] = [];
      sound(); paint(); list.select(item.id, true); s.say('Campo limpo.');
    }
    function sound() { C.sound('back'); }
    s.actions([{ pad: 'confirm', label: 'Editar', onClick: function () { var item = list.selected(); if (item) edit(item.id); } }, { pad: 'action1', label: 'Limpar', onClick: clear }, { pad: 'back', label: 'Concluir', onClick: function () { s.back(); } }]);
    s.body.appendChild(list.el); paint(); list.focus();
    return s.done;
  }

  // ---- Aba -------------------------------------------------------------------------------------------------------------------
  C.register({ id: 'add', label: 'Adicionar jogo', title: 'Adicionar jogo', create: function (ctx) {
    var shell = ctx.screen, draft = blank();
    var el = make('div', 'ct-two ct-add'), left = make('div', 'ct-col'), side = make('div', 'ct-side');
    el.appendChild(left); el.appendChild(side);
    var list = Ui.list({ ariaLabel: 'Cadastro de jogo', pageSize: 6, onMove: function () { C.sound('move'); }, onPick: function (item) { C.sound('confirm'); act(item.id); } });
    left.appendChild(list.el);
    var coverPreview = { path: '', url: '' }, ticket = 0;

    function rowsNow() {
      var rowsOut = [
        { id: 'exe', label: 'Executável do jogo', hint: draft.executable ? C.leaf(draft.executable) : 'Escolher o arquivo do jogo…' },
        { id: 'name', label: 'Nome na biblioteca', hint: draft.title || 'Obrigatório', disabled: false },
        { id: 'sheet', label: 'Ficha do jogo', hint: draft.sheet ? draft.sheet.metadata.title : 'Sem ficha (opcional)' },
        { id: 'cover', label: 'Capa', hint: draft.cover ? C.leaf(draft.cover) : draft.sheet && draft.sheet.cover ? 'Da ficha' : 'Automática' },
        { id: 'wallpaper', label: 'Fundo', hint: draft.wallpaper ? 'Da galeria' : draft.backdrop ? C.leaf(draft.backdrop) : draft.sheet && draft.sheet.backdrop ? 'Da ficha' : 'Automático' },
        { id: 'more', label: 'Mais detalhes', hint: 'Descrição, ano, estúdios, gêneros' },
        { id: 'manifest', label: 'Importar ficha pronta (.json)', hint: '' },
        { id: 'submit', label: 'Adicionar à biblioteca', hint: draft.executable && draft.title ? '' : 'Falta o executável e o nome', disabled: !(draft.executable && draft.title) }];
      return rowsOut;
    }
    function paint() {
      list.setItems(rowsNow());
      side.textContent = '';
      var dl = make('dl', 'ct-facts');
      function fact(name, value) { if (value) { dl.appendChild(make('dt', '', name)); dl.appendChild(make('dd', '', value)); } }
      fact('Executável', draft.executable); fact('Nome', draft.title);
      fact('Ficha', draft.sheet ? draft.sheet.metadata.title : ''); fact('Fundo', draft.wallpaper ? C.wallpaperCaption(draft.wallpaper) : '');
      fact('Ano', draft.year); fact('Descrição', trim(draft.description, 200));
      var cover = draft.cover ? null : draft.sheet ? C.safeImage(draft.sheet.cover, 'catalog') : null;
      if (cover) { cover.className = 'ct-cover'; side.appendChild(cover); }
      if (draft.cover && coverPreview.path === draft.cover && coverPreview.url) { var img = make('img', 'ct-cover'); img.alt = ''; img.src = coverPreview.url; side.appendChild(img); }
      if (!dl.children.length) side.appendChild(make('p', 'ct-note', 'Escolha o executável do jogo para começar. Nada é aberto.'));
      else side.appendChild(dl);
    }
    function loadCoverPreview(path) {
      var mine = ++ticket; coverPreview = { path: path, url: '' };
      C.call('/api/files/preview', { path: path }).then(function (data) {
        if (mine !== ticket || !/^image\/(png|jpeg|webp|gif|bmp)$/.test(data.type || '')) return;
        coverPreview.url = 'data:' + data.type + ';base64,' + data.data; paint();
      }, function () { });
    }
    function reset() { draft = blank(); coverPreview = { path: '', url: '' }; ticket++; paint(); }

    function chooseExe() {
      shell.say('Abrindo o navegador de arquivos…');
      return C.config.pickPath({ kind: 'executable', title: 'Escolher o executável do jogo', start: C.parent(draft.executable) || undefined, origin: Ui.config.current() }).then(function (path) {
        shell.say('');
        if (!path) { list.select('exe', true); return; }
        return Ui.confirm({ title: 'Usar este executável?', message: 'Arquivo: ' + C.leaf(path) + '\nPasta: ' + (C.parent(path) || path) + '\nNada será aberto.', confirmLabel: 'Usar este' }).then(function (ok) {
          if (!ok) { list.select('exe', true); return; }
          draft.executable = path;
          if (!draft.nameEdited && !draft.sheet) draft.title = suggestName(path);
          if (!/eglantine\.exe$/i.test(path)) draft.contentPath = '';
          paint(); list.select(draft.title ? 'sheet' : 'name', true);
        });
      }, function (error) { shell.say(error && error.message ? error.message : 'Não foi possível abrir o navegador de arquivos.', true); });
    }
    function chooseName() {
      var suggestions = [suggestName(draft.executable), draft.sheet && draft.sheet.metadata.title].filter(function (n, i, all) { return n && n !== draft.title && all.indexOf(n) === i; });
      return C.config.keyboard.open({ title: 'Nome na biblioteca', value: draft.title, mode: 'text', maxLength: 120, suggestions: suggestions, origin: Ui.config.current(),
        validate: function (t) { return t.trim() ? '' : 'Escreva um nome para o jogo.'; } }).then(function (text) {
        if (text !== null && text !== undefined) { draft.title = text.trim(); draft.nameEdited = true; }
        paint(); list.select('name', true);
      });
    }
    function chooseSheet() {
      return pickSheet(draft.title || suggestName(draft.executable), Ui.config.current()).then(function (result) {
        if (result && result.sheet) {
          var m = result.sheet.metadata; draft.sheet = result.sheet; draft.wallpaper = null;
          if (!draft.nameEdited) draft.title = m.title;
          draft.description = m.description || ''; draft.year = m.year ? String(m.year) : '';
          LISTS.forEach(function (l) { draft[l.id] = (m[l.id] || []).slice(0, C.MAX_ITEMS); });
          shell.say('Ficha escolhida. Você pode ajustar o nome e as informações antes de adicionar.' + (!result.sheet.backdrop ? ' Esta fonte não oferece fundo; escolha um da galeria ou uma imagem do PC.' : ''));
        } else if (result && result.none) { draft.sheet = null; draft.wallpaper = null; }
        paint(); list.select('sheet', true);
      });
    }
    function chooseCover() {
      var options = [{ id: 'pick', label: 'Escolher imagem do PC' }];
      if (draft.cover) options.push({ id: 'clear', label: 'Usar a capa automática' });
      return C.choose({ title: 'Capa do jogo', options: options, origin: Ui.config.current() }).then(function (id) {
        if (id === 'clear') { draft.cover = ''; coverPreview = { path: '', url: '' }; paint(); }
        else if (id === 'pick') {
          return C.config.pickPath({ kind: 'image', title: 'Escolher a capa', start: C.parent(draft.cover) || C.parent(draft.executable) || undefined, origin: Ui.config.current() }).then(function (path) {
            if (path) { draft.cover = path; loadCoverPreview(path); }
            paint();
          }, function (e) { shell.say(e && e.message ? e.message : 'Não foi possível abrir o navegador de arquivos.', true); });
        }
      }).then(function () { list.select('cover', true); });
    }
    function chooseWallpaper() {
      var options = [{ id: 'gallery', label: 'Buscar na galeria', hint: draft.title || draft.sheet ? '' : 'Digite o nome antes' }, { id: 'local', label: 'Escolher imagem do PC' }];
      if (draft.wallpaper || draft.backdrop) options.push({ id: 'clear', label: 'Usar o fundo automático' });
      return C.choose({ title: 'Fundo do jogo', options: options, origin: Ui.config.current() }).then(function (id) {
        if (id === 'clear') { draft.wallpaper = null; draft.backdrop = ''; paint(); }
        else if (id === 'gallery') {
          return C.pickWallpaper({ catalogId: draft.sheet ? draft.sheet.id : undefined, query: (draft.sheet && draft.sheet.metadata.title) || draft.title, title: 'Fundo de ' + (draft.title || 'novo jogo'), origin: Ui.config.current() }).then(function (item) {
            if (item) { draft.wallpaper = item; draft.backdrop = ''; paint(); }
          });
        } else if (id === 'local') {
          return C.config.pickPath({ kind: 'image', title: 'Escolher o fundo', start: C.parent(draft.backdrop) || C.parent(draft.executable) || undefined, origin: Ui.config.current() }).then(function (path) {
            if (path) { draft.backdrop = path; draft.wallpaper = null; paint(); }
          }, function (e) { shell.say(e && e.message ? e.message : 'Não foi possível abrir o navegador de arquivos.', true); });
        }
      }).then(function () { list.select('wallpaper', true); });
    }
    function importManifest() {
      return C.config.pickPath({ kind: 'manifest', title: 'Escolher a ficha pronta (.json)', origin: Ui.config.current() }).then(function (path) {
        if (!path) { list.select('manifest', true); return; }
        return shell.work(function () {
          var known = (C.snapshot() && C.snapshot().registrations || []).length;
          return C.write('/api/hub/import', { manifest: path }, function (state) { return (state.registrations || []).length > known; }).then(C.settle).then(function () {
            C.afterChange(); shell.say('Ficha importada. O jogo já está na biblioteca.'); list.select('manifest', true);
          });
        }, 'Importando a ficha…');
      }, function (e) { shell.say(e && e.message ? e.message : 'Não foi possível abrir o navegador de arquivos.', true); });
    }
    function submit() {
      if (shell.busy) return;
      if (!draft.executable) { shell.say('Escolha o executável do jogo.', true); list.select('exe', true); return; }
      if (!draft.title) { shell.say('Escreva o nome do jogo.', true); list.select('name', true); return; }
      var existing = ((C.snapshot() && C.snapshot().registrations) || []).some(function (r) { return C.sameFile(r.executable, draft.executable); });
      var go = existing ? Ui.confirm({ title: 'Este executável já está cadastrado', message: 'Adicionar de novo pode duplicar o jogo na biblioteca. Para corrigir um jogo existente, use a aba Biblioteca.', confirmLabel: 'Adicionar mesmo assim', cancelLabel: 'Cancelar' }) : Promise.resolve(true);
      return go.then(function (ok) {
        if (!ok) { list.select('submit', true); return; }
        var year = draft.year ? Number(draft.year) : null;
        if (year !== null && (!isFinite(year) || year < 1900 || year > 2199)) { shell.say('O ano precisa estar entre 1900 e 2199.', true); return; }
        var payload = { title: draft.title, executable: draft.executable, contentPath: draft.contentPath, cover: draft.cover, backdrop: draft.backdrop,
          catalogId: draft.sheet ? draft.sheet.id : null, wallpaperId: draft.wallpaper ? draft.wallpaper.id : null, description: draft.description, year: year,
          platforms: C.joinItems(draft.platforms), developers: C.joinItems(draft.developers), publishers: C.joinItems(draft.publishers), genres: C.joinItems(draft.genres) };
        var exe = draft.executable;
        return shell.work(function () {
          return C.write('/api/hub/import', payload, function (state) { return !existing && (state.registrations || []).some(function (r) { return C.sameFile(r.executable, exe); }); }).then(C.settle).then(function (state) {
            var text = state && state.notice && /^Jogo adicionado\./.test(state.notice) ? state.notice : 'Jogo adicionado à biblioteca.';
            reset(); C.afterChange(); shell.say(text); list.select('exe', true);
          });
        }, 'Adicionando o jogo e baixando as imagens…');
      });
    }
    function act(id) {
      if (id === 'exe') chooseExe();
      else if (id === 'name') chooseName();
      else if (id === 'sheet') chooseSheet();
      else if (id === 'cover') chooseCover();
      else if (id === 'wallpaper') chooseWallpaper();
      else if (id === 'more') details(draft, Ui.config.current()).then(function () { paint(); list.select('more', true); });
      else if (id === 'manifest') importManifest();
      else if (id === 'submit') submit();
    }
    // Quadrado limpa o campo em foco (e há o botão na tela).
    function clearRow() {
      var item = list.selected(); if (!item) return;
      var id = item.id;
      if (id === 'exe') { draft.executable = ''; draft.contentPath = ''; if (!draft.nameEdited && !draft.sheet) draft.title = ''; }
      else if (id === 'name') { draft.title = draft.sheet ? draft.sheet.metadata.title : suggestName(draft.executable); draft.nameEdited = false; }
      else if (id === 'sheet') { draft.sheet = null; draft.wallpaper = null; }
      else if (id === 'cover') { draft.cover = ''; coverPreview = { path: '', url: '' }; }
      else if (id === 'wallpaper') { draft.wallpaper = null; draft.backdrop = ''; }
      else return;
      C.sound('back'); paint(); list.select(id, true); shell.say('Campo limpo.');
    }
    return {
      el: el, focus: function () { paint(); list.focus(); }, refresh: function () { },
      onShow: function () { paint(); },
      handleKey: function (event) {
        if (event.keyCode === 1002) { if (!event.repeat) clearRow(); return true; }
        return list.handleKey(event);
      },
      footer: function () { return [{ pad: 'confirm', label: 'Escolher', onClick: function () { var item = list.selected(); if (item) act(item.id); } }, { pad: 'action1', label: 'Limpar', onClick: clearRow }]; },
      dirty: function () { return filled(draft); }, reset: reset
    };
  } });
}());
