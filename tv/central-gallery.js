/* Galeria de fundos da Central do app (B8, B9 e A5 do plano do controle). Só no launcher do PC, carregada sob demanda depois de central.js.
   Grade de miniaturas com direções, prévia em tela cheia e "carregar mais" perto do fim. Serve ao jogo da biblioteca e ao cadastro novo.
   Autor, fonte e licença aparecem como texto: nada aqui abre site externo. */
(function () {
  'use strict';
  var C = SPCentral, Ui = SPUi, make = C.make, COLUMNS = 4;

  // Prévia em tela cheia da imagem em foco. Devolve true se a pessoa escolher usá-la.
  function preview(item, origin) {
    var s = C.screen({ id: 'central-preview', title: 'Prévia do fundo', className: 'ct-preview', origin: origin,
      handleKey: function (event) { if (event.keyCode === 13) { if (!event.repeat) { C.sound('confirm'); s.close(true); } return true; } return false; } });
    var image = C.safeImage(item.preview, 'wallpaper'), caption = make('p', 'ct-caption', C.wallpaperCaption(item)), host = C.sourceHost(item.sourceUrl);
    var frame = make('div', 'ct-preview-frame'); if (image) { image.className = 'ct-preview-image'; frame.appendChild(image); }
    s.body.appendChild(frame); s.body.appendChild(caption);
    if (item.title) s.body.appendChild(make('p', 'ct-note', item.title));
    if (host) s.body.appendChild(make('p', 'ct-note', 'Origem da imagem: ' + host));
    s.actions([{ pad: 'confirm', label: 'Usar este fundo', onClick: function () { C.sound('confirm'); s.close(true); } }, { pad: 'back', label: 'Voltar', onClick: function () { s.back(); } }]);
    return s.done.then(function (ok) { return ok === true; });
  }

  // options: { gameId, catalogId, query, title, origin }. Devolve a imagem escolhida (objeto da galeria) ou null.
  function pick(options) {
    options = options || {};
    var query = String(options.query || '').trim(), images = [], page = 0, hasMore = false, ticket = 0, loading = false, focus = -1, tiles = [];
    var s = C.screen({ id: 'central-gallery', title: options.title || 'Escolher fundo', subtitle: 'Imagens de alta resolução de fontes públicas. Escolha uma para ver a prévia.', className: 'ct-gallery', origin: options.origin,
      handleKey: handleKey });
    var search = make('button', 'ct-search'), grid = make('div', 'ct-grid'), box = make('div', 'ct-grid-box');
    search.type = 'button'; search.tabIndex = -1; search.onmousedown = function (e) { e.preventDefault(); }; search.onclick = function () { C.sound('confirm'); ask(); };
    box.setAttribute('data-scroll', ''); box.appendChild(grid); s.body.appendChild(search); s.body.appendChild(box);

    function paintSearch() { search.textContent = 'Buscar fundo: ' + (query || 'digite o nome do jogo'); }
    function paint() {
      grid.textContent = ''; tiles = [];
      images.forEach(function (item, i) {
        var tile = make('button', 'ct-tile'); tile.type = 'button'; tile.tabIndex = -1; tile.setAttribute('aria-label', 'Ver fundo ' + item.width + ' por ' + item.height + ', ' + item.source);
        var thumb = C.safeImage(item.thumbnail, 'wallpaper'); if (thumb) tile.appendChild(thumb);
        tile.appendChild(make('strong', '', (item.width >= 3840 && item.height >= 2160 ? '4K · ' : '') + item.width + ' × ' + item.height));
        tile.appendChild(make('span', 'ct-note', item.source || ''));
        tile.onmousedown = function (e) { e.preventDefault(); }; tile.onclick = function () { setFocus(i); C.sound('confirm'); choose(i); };
        grid.appendChild(tile); tiles.push(tile);
      });
      paintSearch();
      if (focus >= images.length) focus = images.length - 1;
      if (focus >= 0) setFocus(focus, true); else if (focus === -1 && s.list === null) Ui.config.focus(search);
      paintFooter();
    }
    function paintFooter() {
      s.actions([{ pad: 'confirm', label: focus === -1 ? 'Digitar' : 'Ver prévia', onClick: function () { if (focus === -1) ask(); else choose(focus); } },
        { pad: 'action1', label: 'Carregar mais', disabled: !hasMore || loading, onClick: function () { more(); } },
        { pad: 'menu', label: 'Buscar outro nome', onClick: function () { ask(); } },
        { pad: 'back', label: 'Voltar', onClick: function () { s.back(); } }]);
    }
    function setFocus(index, quiet) {
      focus = Math.max(-1, Math.min(images.length - 1, index));
      var target = focus === -1 ? search : tiles[focus];
      if (target) { Ui.config.focus(target); Ui.scrollInto(target, box); if (focus === -1) box.scrollTop = 0; }
      if (!quiet) C.sound('move');
      // Perto do fim, traz a próxima página sem a pessoa precisar pedir.
      if (focus >= 0 && hasMore && !loading && focus >= images.length - COLUMNS * 2) more();
    }
    function handleKey(event) {
      var k = event.keyCode, n = images.length;
      if (k === 13) { if (!event.repeat) { if (focus === -1) { C.sound('confirm'); ask(); } else if (n) { C.sound('confirm'); choose(focus); } } return true; }
      if (k === 1002) { if (!event.repeat) more(); return true; }
      if (k === 1007) { if (!event.repeat) ask(); return true; }
      if (k === 37) { if (focus > 0 && focus % COLUMNS > 0) setFocus(focus - 1); return true; }
      if (k === 39) { if (focus >= 0 && focus + 1 < n && (focus + 1) % COLUMNS !== 0) setFocus(focus + 1); return true; }
      if (k === 38) { if (focus >= COLUMNS) setFocus(focus - COLUMNS); else if (focus >= 0) setFocus(-1); return true; }
      if (k === 40) { if (focus === -1) { if (n) setFocus(0); } else if (focus + COLUMNS < n) setFocus(focus + COLUMNS); else if (Math.floor((n - 1) / COLUMNS) > Math.floor(focus / COLUMNS)) setFocus(n - 1); else if (hasMore) more(); return true; }
      if (k === 1003 || k === 1004) { if (n) setFocus(focus < 0 ? 0 : focus + (k === 1003 ? -COLUMNS * 2 : COLUMNS * 2)); return true; }
      if (k === 1005) { if (n) setFocus(0); return true; }
      if (k === 1006) { if (n) setFocus(n - 1); return true; }
      return false;
    }
    function choose(index) {
      var item = images[index]; if (!item || s.closed) return;
      preview(item, tiles[index]).then(function (ok) { if (ok && !s.closed) s.close(item); });
    }
    function ask() {
      if (s.closed) return;
      C.config.keyboard.open({ title: 'Buscar fundo', value: query, mode: 'search', maxLength: 120, origin: search }).then(function (text) {
        if (text === null || text === undefined || s.closed) return;
        query = text.trim(); paintSearch(); run(false);
      });
    }
    function more() { if (!hasMore || loading || s.closed) return; run(true); }
    function run(append) {
      if (query.length < 2) { s.say('Digite pelo menos duas letras do nome do jogo.'); return; }
      var mine = ++ticket;
      if (!append) { images = []; page = 0; hasMore = false; focus = -1; paint(); }
      loading = true; paintFooter(); s.say('Buscando fundos em alta resolução…');
      var suffix = options.gameId ? '&gameId=' + encodeURIComponent(options.gameId) : options.catalogId ? '&catalogId=' + encodeURIComponent(options.catalogId) : '';
      C.call('/api/hub/wallpapers/search?query=' + encodeURIComponent(query) + '&page=' + (page + 1) + suffix).then(function (result) {
        if (mine !== ticket || s.closed) return;
        var known = {}; images.forEach(function (i) { known[i.id] = true; });
        (result.images || []).forEach(function (item) { if (!known[item.id] && C.safeImage(item.thumbnail, 'wallpaper') && /^\/api\/hub\/wallpapers\/image\//.test(item.preview || '')) images.push(item); });
        page++; hasMore = !!result.hasMore; loading = false; paint();
        s.say([images.length ? images.length + ' imagens. Escolha uma para ver a prévia.' : 'Nenhum fundo encontrado. Tente outro nome ou escolha uma imagem do PC.'].concat(result.warnings || [], result.cached ? ['Resultados guardados neste PC.'] : []).join(' '));
        if (!append && images.length) setFocus(0, true);
      }, function (error) {
        if (mine !== ticket || s.closed) return;
        loading = false; paintFooter(); s.say(error && error.message ? error.message : 'Não foi possível buscar fundos agora.', true);
      });
    }
    paint(); Ui.config.focus(search);
    if (query.length >= 2) run(false); else s.say('Digite o nome do jogo para buscar fundos.');
    return s.done;
  }

  C.pickWallpaper = pick; C.previewWallpaper = preview;
}());
