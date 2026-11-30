/* Navegador de pastas e arquivos para o controle (spec do controle, fase 2). Só no launcher do PC: carregado sob demanda
   por loadPcUi() junto com ui-stack.js e ui-controls.js; a TV nunca recebe este arquivo.
   Substitui o seletor do Windows, que tira o foco do launcher. Tudo funciona só com direções, confirmar e voltar:
   esquerda/direita trocam entre Locais e a lista, confirmar abre ou escolhe, voltar sobe uma pasta (e fecha na raiz).
   Os caminhos vêm do PC (/api/files/*); aqui só se mostra o que ele devolve. Nada disto vai para log. */
var SPFileBrowser = (function () {
  'use strict';
  var Ui = SPUi, active = null;
  var GROUPS = { recent: 'Recente', games: 'Jogos', steam: 'Steam', drive: 'Disco' };
  var TITLES = { folder: 'Escolher pasta', executable: 'Escolher o executável do jogo', image: 'Escolher imagem', manifest: 'Escolher arquivo de configuração', content: 'Escolher arquivo' };
  var PREVIEW_DELAY = 250;

  function make(tag, className, text) {
    var node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined) node.textContent = text;
    return node;
  }
  function leaf(path) { var parts = String(path || '').split('\\').filter(Boolean); return parts.length ? parts[parts.length - 1] : String(path || ''); }
  function formatSize(bytes) {
    if (typeof bytes !== 'number' || bytes < 0) return '';
    if (bytes < 1024) return bytes + ' B';
    var units = ['KB', 'MB', 'GB', 'TB'], value = bytes / 1024, i = 0;
    while (value >= 1024 && i < units.length - 1) { value /= 1024; i++; }
    return (value >= 100 ? Math.round(value) : Math.round(value * 10) / 10).toString().replace('.', ',') + ' ' + units[i];
  }
  // Mensagem para a pessoa: o PC já devolve texto em português com a próxima ação; só a recusa de sessão precisa de ajuda.
  function friendly(error) {
    if (error && (error.status === 401 || error.status === 403)) return 'O launcher não reconheceu esta janela. Feche e abra o ' + (typeof SPBrand !== 'undefined' && SPBrand.name ? SPBrand.name : 'Streemu Play') + ' de novo.';
    return (error && error.message) || 'Não foi possível ler o PC agora. Tente de novo.';
  }

  // options: { kind: 'folder'|'executable'|'image'|'manifest'|'content', title, start, origin, api }.
  // Devolve o caminho escolhido, ou null se a pessoa cancelar. Cada chamada à rede passa por options.api (a conexão do launcher).
  function open(options) {
    options = options || {};
    var kind = TITLES[options.kind] ? options.kind : 'folder';
    var call = options.api || (typeof api === 'function' ? api : null);
    if (!call) return Promise.reject(Error('O navegador de arquivos precisa da conexão com o PC.'));
    if (active) return Promise.resolve(null); // um navegador por vez
    return new Promise(function (resolve) {
      var listing = null, found = [], cursor = null, placesData = null, pane = 'places', loading = false, ticket = 0, closed = false, done = false;
      var previewTimer = null, previewTicket = 0, handle = null;

      // ---- Tela ----------------------------------------------------------------------------------------------------
      var root = make('div', 'fb-root'); root.setAttribute('role', 'dialog'); root.setAttribute('aria-modal', 'true'); root.setAttribute('aria-label', options.title || TITLES[kind]);
      var box = make('div', 'fb-box');
      var title = make('h2', 'fb-title', options.title || TITLES[kind]);
      var pathLine = make('div', 'fb-path', 'Escolha um local');
      var body = make('div', 'fb-body' + (kind === 'image' ? ' with-preview' : ''));
      var placesPane = make('section', 'fb-pane fb-places'); placesPane.appendChild(make('h3', 'fb-heading', 'Locais'));
      var filesPane = make('section', 'fb-pane fb-files'); filesPane.appendChild(make('h3', 'fb-heading', kind === 'folder' ? 'Pastas' : 'Pastas e arquivos'));
      var state = make('div', 'fb-state'); state.setAttribute('role', 'status'); state.setAttribute('aria-live', 'polite');
      var placesList = Ui.list({ ariaLabel: 'Locais', pageSize: 6, onPick: pickPlace, onMove: function () { paintFooter(); } });
      var itemsList = Ui.list({ ariaLabel: 'Pastas e arquivos', pageSize: 8, onPick: pickItem, onMove: moved });
      placesPane.appendChild(placesList.el); filesPane.appendChild(itemsList.el);
      var previewBox = make('aside', 'fb-preview'), previewImage = make('img', 'fb-preview-image'), previewNote = make('div', 'fb-preview-note', '');
      previewImage.alt = ''; previewImage.hidden = true; previewBox.appendChild(previewImage); previewBox.appendChild(previewNote);
      body.appendChild(placesPane); body.appendChild(filesPane);
      if (kind === 'image') body.appendChild(previewBox);
      var foot = Ui.footer([]);
      box.appendChild(title); box.appendChild(pathLine); box.appendChild(body); box.appendChild(state); box.appendChild(foot.el); root.appendChild(box);

      function say(text, isError) { state.textContent = text || ''; state.classList.toggle('error', !!isError); }
      function activeList() { return pane === 'places' ? placesList : itemsList; }
      function hasEnabled(list) { return list.items().some(function (item) { return !item.disabled; }); }

      function paintFooter() {
        var list = activeList(), item = list.selected(), confirmLabel = 'Abrir';
        if (item) confirmLabel = item.kind === 'file' ? 'Escolher' : item.kind === 'cur' ? 'Usar esta pasta' : item.kind === 'more' ? 'Mostrar mais' : item.kind === 'clear' ? 'Limpar' : 'Abrir';
        var back = pane === 'items' && listing ? (listing.parent ? 'Subir uma pasta' : 'Locais') : 'Cancelar';
        var actions = [{ pad: 'confirm', label: confirmLabel, onClick: function () { var current = activeList().selected(); if (current) (pane === 'places' ? pickPlace : pickItem)(current); } }];
        if (kind === 'folder') actions.push({ pad: 'action1', label: 'Usar esta pasta', disabled: !listing, onClick: useCurrent });
        actions.push({ pad: 'dpad', label: 'Locais e lista', onClick: function () { setPane(pane === 'places' ? 'items' : 'places'); } });
        actions.push({ pad: 'l1', label: 'Página ▲', onClick: function () { list.move(-(list === itemsList ? 8 : 6)); } });
        actions.push({ pad: 'r1', label: 'Página ▼', onClick: function () { list.move(list === itemsList ? 8 : 6); } });
        actions.push({ pad: 'menu', label: 'Cancelar', onClick: function () { finish(null); } });
        actions.push({ pad: 'back', label: back, onClick: function () { if (goBack()) finish(null); } });
        foot.set(actions);
      }

      function setPane(next) {
        pane = next;
        placesPane.classList.toggle('active', pane === 'places'); filesPane.classList.toggle('active', pane === 'items');
        var on = activeList(), off = pane === 'places' ? itemsList : placesList;
        off.focused = false;
        // Pasta vazia: o foco vai para a própria lista (sem item), para que voltar suba uma pasta em vez de fechar.
        if (hasEnabled(on)) on.focus(); else Ui.config.focus(on.el);
        paintFooter();
      }

      // ---- Locais --------------------------------------------------------------------------------------------------
      function placeItems() {
        var out = (placesData.places || []).map(function (place) {
          return { id: place.id, label: place.label, hint: GROUPS[place.group] || '', kind: 'place', path: place.path };
        });
        if (placesData.hasRecent) out.push({ id: 'clear-recent', label: 'Limpar recentes', hint: '', kind: 'clear' });
        return out;
      }
      function loadPlaces() {
        return call('/api/files/places').then(function (data) {
          if (closed) return null;
          placesData = data || { places: [], last: {}, hasRecent: false };
          placesList.setItems(placeItems());
          return placesData;
        });
      }
      function pickPlace(item) {
        if (loading || !item) return;
        if (item.kind === 'clear') {
          call('/api/files/recent/clear', {}).then(function () { return loadPlaces(); }).then(function () { if (!closed) { say('Recentes limpos.'); paintFooter(); } },
            function (e) { if (!closed) say(friendly(e), true); });
          return;
        }
        show(item.path, null);
      }

      // ---- Pastas e arquivos ---------------------------------------------------------------------------------------
      function rows() {
        var out = [];
        if (kind === 'folder' && listing) out.push({ id: 'cur', label: 'Usar esta pasta', hint: leaf(listing.path), kind: 'cur', path: listing.path });
        found.forEach(function (item) {
          var folder = item.type === 'folder';
          out.push({ id: 'p:' + item.path, label: item.name, kind: folder ? 'folder' : 'file', path: item.path, disabled: !!item.disabled,
            hint: folder ? (item.reason ? item.reason : 'Pasta') : [formatSize(item.size), item.reason || ''].filter(Boolean).join(' · ') });
        });
        if (cursor) out.push({ id: 'more', label: 'Mostrar mais', hint: '', kind: 'more' });
        if (!out.length) out.push({ id: 'empty', label: kind === 'folder' ? 'Esta pasta não tem subpastas.' : 'Nada para escolher nesta pasta.', hint: '', kind: 'empty', disabled: true });
        return out;
      }
      function paintListing(focusId) {
        pathLine.textContent = listing ? listing.driveLabel + '  ›  ' + listing.path : 'Escolha um local';
        itemsList.focused = false;
        itemsList.setItems(rows());
        var wanted = null;
        itemsList.items().forEach(function (item) { if (item.id === focusId && !item.disabled) wanted = item.id; });
        if (wanted !== null) itemsList.select(wanted, false); else {
          var first = itemsList.items().filter(function (item) { return !item.disabled; })[0];
          if (first) itemsList.select(first.id, false);
        }
        setPane('items');
      }
      function show(path, focusId) {
        var mine = ++ticket; loading = true; say('Lendo a pasta…');
        return call('/api/files/list', { path: path, kind: kind }).then(function (data) {
          if (mine !== ticket || closed) return false;
          loading = false; listing = data; found = data.items.slice(); cursor = data.next || null; say('');
          paintListing(focusId); if (listing.truncated) say('A pasta tem itens demais: só os primeiros ' + listing.total + ' aparecem.');
          return true;
        }, function (e) {
          if (mine !== ticket || closed) return false;
          loading = false; say(friendly(e), true); paintFooter(); return false;
        });
      }
      function loadMore() {
        if (loading || !cursor || !listing) return;
        var mine = ++ticket; loading = true; say('Lendo mais itens…');
        call('/api/files/list', { path: listing.path, kind: kind, cursor: cursor }).then(function (data) {
          if (mine !== ticket || closed) return;
          loading = false; var firstNew = data.items[0];
          found = found.concat(data.items); cursor = data.next || null; say('');
          itemsList.focused = false; itemsList.setItems(rows());
          setPane('items'); if (firstNew) itemsList.select('p:' + firstNew.path, true);
        }, function (e) { if (mine !== ticket || closed) return; loading = false; say(friendly(e), true); });
      }
      function pickItem(item) {
        if (loading || !item) return;
        if (item.kind === 'folder') show(item.path, null);
        else if (item.kind === 'file') choose(item.path);
        else if (item.kind === 'cur') useCurrent();
        else if (item.kind === 'more') loadMore();
      }
      function moved(item) {
        paintFooter();
        if (kind !== 'image') return;
        clearTimeout(previewTimer); previewTicket++;
        if (!item || item.kind !== 'file') { hidePreview(''); return; }
        var mine = previewTicket;
        hidePreview('Carregando a prévia…');
        previewTimer = setTimeout(function () {
          call('/api/files/preview', { path: item.path }).then(function (data) {
            if (mine !== previewTicket || closed) return;
            previewImage.src = 'data:' + data.type + ';base64,' + data.data; previewImage.hidden = false; previewNote.textContent = item.label;
          }, function (e) { if (mine !== previewTicket || closed) return; hidePreview(friendly(e)); });
        }, PREVIEW_DELAY);
      }
      function hidePreview(text) { previewImage.hidden = true; previewNote.textContent = text || ''; }

      // ---- Voltar e escolher ---------------------------------------------------------------------------------------
      // true: fecha o navegador; false: só subiu uma pasta (ou cancelou a leitura em andamento).
      function goBack() {
        if (loading) { ticket++; loading = false; say(''); paintFooter(); return false; }
        if (pane === 'items' && listing) {
          if (listing.parent) { var from = listing.path; show(listing.parent, 'p:' + from); return false; }
          setPane('places'); return false;
        }
        return true;
      }
      function useCurrent() { if (kind === 'folder' && listing && !loading) choose(listing.path); }
      function choose(path) {
        // O último local e os recentes ficam só no PC; falhar ao guardar não impede a escolha, mas fica no diagnóstico.
        function failed(error) { try { if (typeof SPDiagnostics !== 'undefined') SPDiagnostics.report('file-browser-remember-failed', error); } catch (_) { } }
        try { call('/api/files/remember', { path: path, kind: kind }).then(null, failed); } catch (error) { failed(error); }
        finish(path);
      }
      function finish(value) { if (done) return; done = true; if (handle) handle.close(value); else resolve(value); }

      function onKey(event) {
        var k = event.keyCode;
        if (k === 10009 || event.key === 'Escape') return false; // a pilha chama onBack (e nunca repete)
        if (k === 1007) { if (!event.repeat) finish(null); return true; }
        if (k === 1002) { if (!event.repeat) useCurrent(); return true; }
        if (k === 37) { if (pane === 'items') setPane('places'); return true; }
        if (k === 39) { if (pane === 'places') setPane('items'); return true; }
        if (k === 13 && loading) return true;
        activeList().handleKey(event);
        return true;
      }

      var host = Ui.config.host(); if (host) host.appendChild(root);
      paintFooter();
      handle = Ui.push({
        root: root, id: 'file-browser', origin: options.origin, initialFocus: null,
        onKey: onKey,
        onBack: function () { if (goBack()) { done = true; return true; } return false; },
        onClose: function (result) {
          closed = true; done = true; clearTimeout(previewTimer); ticket++; previewTicket++; active = null;
          if (root.parentNode && root.parentNode.removeChild) root.parentNode.removeChild(root);
          resolve(result === undefined ? null : result);
        }
      });
      active = { close: function () { finish(null); }, handleKey: onKey, root: root, get listing() { return listing; }, get pane() { return pane; }, get loading() { return loading; } };

      // Começa onde a pessoa escolheu da última vez (por tipo), ou no ponto que quem chamou pediu; sem isso, nos Locais.
      say('Lendo os locais…');
      loadPlaces().then(function (data) {
        if (!data || closed) return;
        say('');
        var start = options.start || (data.last && data.last[kind]) || null;
        setPane('places');
        if (start) return show(start, null).then(function (ok) { if (!ok && !closed && loading === false) { setPane('places'); } });
      }, function (e) { if (!closed) { say(friendly(e), true); paintFooter(); } });
    });
  }

  return { open: open, formatSize: formatSize, friendly: friendly, get active() { return active; } };
}());
if (typeof window !== 'undefined') window.SPFileBrowser = SPFileBrowser;
