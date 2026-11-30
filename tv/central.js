/* Central dentro do app (spec do controle, fase 3): biblioteca e cadastro de jogos só com direções, confirmar e voltar.
   Só no launcher do PC: carregado sob demanda por loadPcUi() depois de ui-stack.js, ui-controls.js, keyboard.js e file-browser.js;
   a TV nunca recebe estes arquivos. Usa as mesmas rotas e regras do servidor da Central web (/api/hub/*); aqui só se monta a tela.
   Este arquivo tem a casca (abas, telas empilhadas, listas de escolha, chamadas com prazo próprio); as abas ficam em
   central-library.js e central-add.js, e a galeria de fundos em central-gallery.js. Nenhum caminho vai para log. */
var SPCentral = (function () {
  'use strict';
  var Ui = SPUi;
  var cfg = { api: null, pickPath: null, keyboard: null, refresh: null, brand: 'Streemu Play' };
  var tabs = [], store = { snapshot: null, listeners: [] }, shell = null;

  function make(tag, className, text) {
    var node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined) node.textContent = text;
    return node;
  }
  function configure(options) { Object.keys(options || {}).forEach(function (name) { cfg[name] = options[name]; }); }
  function leaf(path) { var parts = String(path || '').split('\\').filter(Boolean); return parts.length ? parts[parts.length - 1] : String(path || ''); }
  function parent(path) { var parts = String(path || '').split('\\').filter(Boolean); if (parts.length <= 1) return null; parts.pop(); return parts.length === 1 ? parts[0] + '\\' : parts.join('\\'); }
  function sameFile(a, b) { return !!a && !!b && String(a).toLowerCase() === String(b).toLowerCase(); }
  function sound(name) { try { Ui.config.sound(name); } catch (_) { } }

  // ---- Chamadas ao PC -----------------------------------------------------------------------------------------------
  // O launcher dá 5 s a qualquer rota fora da lista dele. Ficha, fundos, cadastro, correção e busca de jogos demoram mais:
  // cada uma tem o seu prazo.
  function limitFor(path) {
    if (/^\/api\/hub\/(import|repair)$/.test(path)) return 60000;
    if (/^\/api\/hub\/games\/[^/]+\/wallpaper$/.test(path)) return 60000;
    if (/^\/api\/hub\/(scan|settings)$/.test(path) || /^\/api\/hub\/games\/[^/]+\/enabled$/.test(path)) return 30000;
    if (/^\/api\/hub\/(catalog|wallpapers)\//.test(path)) return 30000;
    if (path === '/api/hub') return 15000;
    // Configurações do PC (fase 4): leituras e gravações pequenas; instalação, reinício e consulta de versão demoram um pouco mais.
    if (/^\/api\/hub\/(pc-settings|setup|activity|streemu(\/[a-z]+)?|diagnostics|controller-capture(\/cancel)?|update\/ack)$/.test(path) || /^\/api\/pc-settings\/trial(\/(confirm|revert))?$/.test(path)) return 15000;
    if (/^\/api\/hub\/(update|update\/check|update\/apply|restart|quit)$/.test(path) || path === '/api/hub/diagnostics/open' || path === '/api/local-pairing' || path === '/api/hub/samsung-hint/dismiss') return 30000;
    if (/^\/api\/games\/[^/]+\/settings$/.test(path) || path === '/api/displays/game') return 15000;
    // Mover o jogo de tela leva o launcher junto e devolve o foco ao jogo: pode demorar alguns segundos.
    if (/^\/api\/games\/[^/]+\/move-to-display$/.test(path)) return 30000;
    return undefined;
  }
  function call(path, payload) { return cfg.api(path, payload, limitFor(path)); }
  // Gravação. Se o tempo acabar (ou a conexão cair) no meio, a ação pode ter sido feita: consulta o estado antes de qualquer nova
  // tentativa. `landed(snapshot)` diz se a mudança já está lá; sem confirmação, o erro avisa e NADA é repetido sozinho.
  function write(path, payload, landed) {
    return call(path, payload).then(function (snapshot) { return snapshot; }, function (error) {
      if (!error || !error.retryable) throw error;
      return call('/api/hub').then(function (state) {
        if (landed && landed(state)) return state;
        var unsure = Error('O PC demorou a responder e não deu para confirmar a alteração. Confira a biblioteca antes de tentar de novo.');
        unsure.unconfirmed = true; throw unsure;
      }, function () { throw error; });
    });
  }

  // ---- Estado da biblioteca (o mesmo que a Central web lê em /api/hub) ----------------------------------------------------
  function adopt(snapshot) {
    store.snapshot = snapshot;
    store.listeners.slice().forEach(function (listener) { try { listener(snapshot); } catch (_) { } });
    return snapshot;
  }
  function load() { return call('/api/hub').then(adopt); }
  // Resposta de uma gravação: a maioria devolve o estado novo (adota); as que devolvem só "salvo" pedem uma leitura.
  function settle(result) { return result && result.games ? adopt(result) : load(); }
  function subscribe(listener) { store.listeners.push(listener); return function () { var i = store.listeners.indexOf(listener); if (i !== -1) store.listeners.splice(i, 1); }; }
  function snapshot() { return store.snapshot; }
  // Jogos da biblioteca mais os cadastros locais que sumiram da busca (aparecem como indisponíveis, para poder corrigir).
  function rows(state) {
    state = state || store.snapshot || {};
    var out = (state.games || []).slice(), excluded = (state.preferences && state.preferences.excluded) || [];
    (state.registrations || []).forEach(function (r) {
      if (!out.some(function (g) { return g.id === r.id; })) out.push({ id: r.id, name: r.name, origin: 'Cadastro local', executable: r.executable, folder: r.folder, contentPath: r.contentPath, available: r.available, reason: r.reason, enabled: excluded.indexOf(r.id) === -1, hiddenFromScan: true });
    });
    return out;
  }
  function findGame(id, state) { var all = rows(state); for (var i = 0; i < all.length; i++) if (all[i].id === id) return all[i]; return null; }
  function registration(id, state) { state = state || store.snapshot || {}; var all = state.registrations || []; for (var i = 0; i < all.length; i++) if (all[i].id === id) return all[i]; return null; }
  function inLibrary(id, state) { state = state || store.snapshot || {}; return (state.games || []).some(function (g) { return g.id === id; }); }
  function statusOf(game) { return !game.available ? 'Indisponível' : !game.enabled ? 'Oculto' : 'Disponível'; }
  function afterChange() { if (cfg.refresh) { try { var pending = cfg.refresh(); if (pending && pending.catch) pending.catch(function () { }); } catch (_) { } } }
  function formatTime(value) { try { return value ? new Date(value).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : ''; } catch (_) { return ''; } }
  // Texto da imagem escolhida (B9): tamanho, fonte, autor e licença, sempre como texto (sem link para site externo).
  function wallpaperCaption(item) { return item ? [item.width + ' × ' + item.height, item.source, item.artist, item.license].filter(Boolean).join(' · ') : ''; }
  function sourceHost(url) {
    var found = /^https:\/\/(wallhaven\.cc|commons\.wikimedia\.org|store\.steampowered\.com|(?:en|pt)\.wikipedia\.org)\//.exec(url || '');
    return found ? found[1] : '';
  }
  // Só as rotas de imagem do próprio PC viram <img>; qualquer outra coisa é ignorada.
  function safeImage(url, kind) {
    var ok = kind === 'wallpaper' ? /^\/api\/hub\/wallpapers\/image\/wp-[a-f0-9]{32}\/(thumbnail|full)$/.test(url || '')
      : kind === 'catalog' ? /^\/api\/hub\/catalog\/art\/(steam-\d+|wiki-Q\d+)\/(cover|backdrop)$/.test(url || '')
        : /^\/art\/[\w.-]+\/(cover|backdrop|icon)\.jpg(\?[\w=&.-]*)?$/.test(url || '');
    if (!ok) return null;
    var image = make('img', 'ct-image'); image.alt = ''; image.src = url; image.onerror = function () { image.hidden = true; };
    return image;
  }

  // ---- Telas -------------------------------------------------------------------------------------------------------
  // Uma tela cobre a janela, entra na pilha (foco exclusivo, voltar fecha) e tem título, corpo, linha de aviso e rodapé de botões.
  // options: { id, title, subtitle, className, origin, handleKey, onBack, onClose, small }.
  function screen(options) {
    options = options || {};
    var s = { busy: false, closed: false, list: null, result: undefined };
    var root = make('div', 'ct-root' + (options.small ? ' ct-small' : '') + (options.className ? ' ' + options.className : ''));
    root.setAttribute('role', 'dialog'); root.setAttribute('aria-modal', 'true'); root.setAttribute('aria-label', options.title || 'Biblioteca');
    var box = make('div', 'ct-box'), head = make('div', 'ct-head'), title = make('h2', 'ct-title', options.title || ''), sub = make('p', 'ct-sub', options.subtitle || '');
    var body = make('div', 'ct-body'), state = make('div', 'ct-state'), foot = Ui.footer([]);
    state.setAttribute('role', 'status'); state.setAttribute('aria-live', 'polite');
    head.appendChild(title); head.appendChild(sub);
    [head, body, state, foot.el].forEach(function (n) { box.appendChild(n); }); root.appendChild(box);
    s.root = root; s.head = head; s.title = title; s.sub = sub; s.body = body; s.state = state; s.footer = foot;
    var ended; s.done = new Promise(function (resolve) { ended = resolve; });
    s.say = function (text, error) { state.textContent = text || ''; state.classList.toggle('error', !!error); };
    s.actions = function (actions) { foot.set(actions); };
    // Uma operação por vez por tela: o segundo confirmar enquanto espera não repete a ação.
    s.work = function (task, text) {
      if (s.busy) return Promise.resolve();
      s.busy = true; root.classList.add('busy'); if (text) s.say(text);
      function finish() { s.busy = false; root.classList.remove('busy'); }
      return Promise.resolve().then(task).then(function (value) { finish(); return value; }, function (error) {
        finish(); sound('back'); s.say(error && error.message ? error.message : 'Não foi possível concluir. Tente de novo.', true);
        if (typeof SPDiagnostics !== 'undefined') { try { SPDiagnostics.report('central-action-failed', error); } catch (_) { } }
      });
    };
    var host = Ui.config.host(); if (host) host.appendChild(root);
    var handle = Ui.push({
      root: root, id: options.id || 'central', origin: options.origin, initialFocus: null,
      onKey: function (event) {
        if (options.handleKey && options.handleKey(event) === true) return true;
        if (s.list && s.list.handleKey(event)) return true;
        return false;
      },
      onBack: function (event) {
        if (s.busy) { s.say('Aguarde a operação terminar.'); return false; }
        return options.onBack ? options.onBack(event) : true;
      },
      onClose: function (result) {
        s.closed = true; s.result = result;
        if (root.parentNode && root.parentNode.removeChild) root.parentNode.removeChild(root);
        if (options.onClose) { try { options.onClose(result); } catch (_) { } }
        ended(result === undefined ? null : result);
      }
    });
    s.close = function (result) { return handle.close(result); };
    // O mesmo que apertar voltar: respeita a espera e a pergunta de descartar (botão do rodapé e botão do controle fazem a mesma coisa).
    s.back = function () {
      if (s.closed) return;
      if (s.busy) { s.say('Aguarde a operação terminar.'); return; }
      if (!options.onBack || options.onBack({ keyCode: 10009 }) !== false) s.close();
    };
    // Lista de itens da tela: o foco e a rolagem seguem o item; confirmar escolhe (sem repetir).
    s.useList = function (listOptions) {
      var picker = listOptions.onPick;
      listOptions.onPick = function (item) { if (s.closed) return; sound('confirm'); picker(item); };
      listOptions.onMove = listOptions.onMove || function () { sound('move'); };
      s.list = Ui.list(listOptions); return s.list;
    };
    return s;
  }

  // Escolha de uma opção entre poucas (filtro da biblioteca, de onde vem o fundo...). Devolve o id escolhido ou null.
  function choose(options) {
    var s = screen({ id: 'central-choose', title: options.title, subtitle: options.subtitle || '', small: true, origin: options.origin });
    var list = s.useList({ ariaLabel: options.title, selectedId: options.selected, pageSize: 5, onPick: function (item) { s.close(item.id); } });
    list.setItems(options.options);
    s.body.appendChild(list.el);
    s.actions([{ pad: 'confirm', label: 'Escolher', onClick: function () { var item = list.selected(); if (item) { sound('confirm'); s.close(item.id); } } },
      { pad: 'back', label: 'Voltar', onClick: function () { s.back(); } }]);
    list.focus();
    return s.done;
  }

  // Mover o jogo em execução para outra tela (botão Tela do topo do launcher). Lê /api/displays/game, mostra as telas com a atual marcada
  // e, ao confirmar, chama /api/games/{jogo}/move-to-display. Fecha depois de mover (o PC esconde o launcher e entrega o foco ao jogo).
  // Devolve true se algum movimento deu certo.
  function chooseDisplay(options) {
    options = options || {};
    var data = null, moved = false;
    var s = screen({ id: 'central-displays', title: 'Mover o jogo de tela', subtitle: 'Escolha onde o jogo deve aparecer.', small: true, className: 'ct-displays', origin: options.origin });
    var list = s.useList({ ariaLabel: 'Telas do PC', pageSize: 4, onPick: function (item) { pick(item); } });
    s.body.appendChild(list.el);
    function paint() {
      // Sem jogo aberto não há o que mover: a lista fica vazia e o aviso explica.
      var shown = data && data.running ? data.displays || [] : [];
      list.setItems(shown.map(function (d) { return { id: d.id, label: d.label || 'Tela', checked: !!d.current }; }));
      // Etiquetas depois do nome: Atual, Principal, TV. O ✓ da lista já marca a escolhida; a etiqueta diz o mesmo em palavras.
      Array.prototype.forEach.call(list.el.querySelectorAll('button'), function (b) {
        var d = null; shown.forEach(function (x) { if (String(x.id) === b.getAttribute('data-item')) d = x; });
        if (!d) return;
        var badges = make('span', 'ct-badges');
        if (d.current) badges.appendChild(make('span', 'ct-badge now', 'Jogo aqui'));
        if (d.primary) badges.appendChild(make('span', 'ct-badge', 'Principal'));
        if (d.tv) badges.appendChild(make('span', 'ct-badge tv', 'TV'));
        b.appendChild(badges);
      });
    }
    function read() {
      return call('/api/displays/game').then(function (result) {
        data = result || { displays: [], running: null }; s.say(''); paint();
        var current = (data.displays || []).filter(function (d) { return d.current; })[0], first = (data.displays || [])[0];
        if (!data.running) s.say('Nenhum jogo está aberto agora.');
        else if (!(data.displays || []).length) s.say('O PC não informou nenhuma tela.', true);
        else list.select((current || first).id, true);
      });
    }
    function pick(item) {
      if (!data || !data.running) return;
      var d = (data.displays || []).filter(function (x) { return String(x.id) === String(item.id); })[0];
      if (!d) return;
      if (d.current) { s.say('O jogo já está nesta tela.'); return; }
      s.work(function () {
        return call('/api/games/' + encodeURIComponent(data.running) + '/move-to-display', { display: d.id }).then(function () {
          moved = true;
          // Relê para marcar a tela nova; se a leitura falhar, marca na mão (o movimento já deu certo).
          return call('/api/displays/game').then(function (result) { data = result || data; }, function () {
            data.displays = (data.displays || []).map(function (x) { return Object.assign({}, x, { current: String(x.id) === String(d.id) }); });
          }).then(function () {
            // O PC esconde o launcher e devolve o foco ao jogo: o seletor fecha para não reaparecer velho na próxima abertura.
            s.close(true);
          });
        });
      }, 'Movendo…');
    }
    s.actions([{ pad: 'confirm', label: 'Mover para esta tela', onClick: function () { var item = list.selected(); if (item) { sound('confirm'); pick(item); } } },
      { pad: 'back', label: 'Fechar', onClick: function () { s.back(); } }]);
    s.work(read, 'Lendo as telas…');
    return s.done.then(function () { return moved; });
  }

  // Lista de textos (plataformas, estúdios, editoras, gêneros). O app monta o ";" que o servidor espera: dentro de um item ele é proibido.
  var MAX_ITEMS = 20, MAX_TOTAL = 1000, MAX_ITEM = 120;
  function joinItems(items) { return items.join('; '); }
  function splitItems(text) { return String(text || '').split(';').map(function (t) { return t.trim(); }).filter(Boolean).slice(0, MAX_ITEMS); }
  function editItems(options) {
    var items = (options.items || []).slice(), s = screen({ id: 'central-items', title: options.title, subtitle: 'Cada item é uma linha. Concluir mantém as mudanças.', small: true, origin: options.origin,
      // Quadrado remove o item em foco (e há o botão na tela).
      handleKey: function (event) { if (event.keyCode === 1002) { if (!event.repeat) remove(); return true; } return false; } });
    var list = s.useList({ ariaLabel: options.title, pageSize: 5, onPick: function (item) { edit(item.id); } });
    function validate(text, index) {
      var value = String(text || '').trim();
      if (!value) return 'Escreva o texto do item.';
      if (value.indexOf(';') !== -1) return 'Não use ponto e vírgula dentro do item.';
      var others = items.filter(function (_, i) { return i !== index; });
      if (others.length + 1 > MAX_ITEMS) return 'No máximo ' + MAX_ITEMS + ' itens.';
      if (joinItems(others.concat([value])).length > MAX_TOTAL) return 'A lista ficou grande demais. Tire algum item.';
      return '';
    }
    function paint() {
      var rowsOut = items.map(function (text, i) { return { id: 'i' + i, label: text, hint: 'Editar' }; });
      rowsOut.push({ id: 'add', label: 'Adicionar item', hint: items.length >= MAX_ITEMS ? 'Limite de ' + MAX_ITEMS : '', disabled: items.length >= MAX_ITEMS });
      list.setItems(rowsOut); s.say(items.length ? items.length + (items.length === 1 ? ' item' : ' itens') + '.' : 'Nenhum item ainda.');
    }
    function edit(id) {
      var index = id === 'add' ? -1 : Number(String(id).slice(1));
      cfg.keyboard.open({ title: options.title, value: index === -1 ? '' : items[index], mode: 'text', maxLength: MAX_ITEM, validate: function (text) { return validate(text, index); } }).then(function (text) {
        if (text === null || text === undefined || s.closed) { list.focus(); return; }
        text = text.trim();
        if (index === -1) items.push(text); else items[index] = text;
        var seen = {}; items = items.filter(function (t) { var key = t.toLowerCase(); if (seen[key]) return false; seen[key] = true; return true; });
        paint(); list.select(index === -1 ? 'add' : id, true);
      });
    }
    function remove() {
      var item = list.selected(); if (!item || item.id === 'add') return;
      items.splice(Number(String(item.id).slice(1)), 1); sound('back'); paint(); s.say('Item removido.');
    }
    s.actions([{ pad: 'confirm', label: 'Editar', onClick: function () { var item = list.selected(); if (item) edit(item.id); } },
      { pad: 'action1', label: 'Remover', onClick: remove },
      { pad: 'back', label: 'Concluir', onClick: function () { s.back(); } }]);
    s.body.appendChild(list.el); paint(); list.focus();
    // Voltar e Concluir fazem o mesmo: o que foi feito fica (é só um rascunho do formulário, que só vira jogo ao adicionar).
    return s.done.then(function () { return items.slice(); });
  }

  // ---- Casca: abas Biblioteca e Adicionar jogo -----------------------------------------------------------------------------
  function register(tab) { if (!tabs.some(function (t) { return t.id === tab.id; })) tabs.push(tab); }

  function open(options) {
    options = options || {};
    if (shell) return Promise.resolve(shell);
    if (!tabs.length) return Promise.reject(Error('A biblioteca não carregou. Reinicie o ' + cfg.brand + '.'));
    var s = screen({
      id: 'central', title: 'Jogos', subtitle: '', className: 'ct-shell', origin: options.origin,
      handleKey: function (event) {
        var k = event.keyCode;
        // L1/R1 trocam de aba (na biblioteca as páginas da lista ficam em L2/R2 e nas direções).
        if (k === 1003 || k === 1004) { if (!event.repeat) go(k === 1003 ? -1 : 1); return true; }
        var panel = panels[active]; return !!(panel && panel.handleKey && panel.handleKey(event));
      },
      onBack: function () {
        var dirty = tabs.some(function (t, i) { return panels[i] && panels[i].dirty && panels[i].dirty(); });
        if (!dirty) return true;
        Ui.confirm({ title: 'Descartar o que você preencheu?', message: 'O jogo que você está adicionando ainda não foi salvo. Se sair agora, o que foi preenchido se perde.',
          confirmLabel: 'Descartar', cancelLabel: 'Continuar editando', danger: true }).then(function (discard) {
          if (discard) { tabs.forEach(function (t, i) { if (panels[i] && panels[i].reset) panels[i].reset(); }); s.close(); }
        });
        return false;
      },
      onClose: function () { shell = null; unsubscribe(); afterChange(); }
    });
    shell = s;
    var active = 0, panels = [], tabButtons = [];
    var bar = make('div', 'ct-tabs'); bar.setAttribute('role', 'tablist');
    tabs.forEach(function (tab, i) {
      var b = make('button', 'ct-tab', tab.label); b.type = 'button'; b.tabIndex = -1; b.setAttribute('role', 'tab');
      b.onmousedown = function (e) { e.preventDefault(); }; b.onclick = function () { show(i, true); };
      bar.appendChild(b); tabButtons.push(b);
    });
    s.head.appendChild(bar);
    tabs.forEach(function (tab, i) {
      var panel = tab.create({ screen: s, central: api, go: function (id, data) { var at = tabs.findIndex(function (t) { return t.id === id; }); if (at !== -1) show(at, true, data); } });
      panel.el.hidden = i !== 0; panel.el.classList.add('ct-panel'); s.body.appendChild(panel.el); panels.push(panel);
    });
    function paintFooter() {
      var panel = panels[active], own = panel && panel.footer ? panel.footer() : [];
      // L1 e R1 aparecem como um item só: o rodapé fica curto e o símbolo mostra os dois botões.
      var tabsHint = tabs.length > 1 ? [{ pad: 'l1', pad2: 'r1', label: 'Abas', onClick: function () { go(1); } }] : [];
      s.actions(own.concat(tabsHint, [{ pad: 'back', label: 'Fechar', onClick: function () { s.back(); } }]));
    }
    function show(index, focus, data) {
      if (index < 0 || index >= tabs.length) return;
      if (s.busy) { s.say('Aguarde a operação terminar.'); return; }
      active = index;
      panels.forEach(function (p, i) { p.el.hidden = i !== index; tabButtons[i].classList.toggle('active', i === index); tabButtons[i].setAttribute('aria-selected', String(i === index)); });
      s.title.textContent = tabs[index].title || tabs[index].label; s.sub.textContent = '';
      s.say(''); paintFooter();
      if (panels[index].onShow) panels[index].onShow(data);
      if (focus && panels[index].focus) panels[index].focus();
      sound('move');
    }
    function go(step) { show((active + step + tabs.length) % tabs.length, true); }
    api.repaintFooter = paintFooter;
    var unsubscribe = subscribe(function () { panels.forEach(function (p) { if (p.refresh) p.refresh(); }); });
    var start = Math.max(0, tabs.findIndex(function (t) { return t.id === options.tab; }));
    s.say('Lendo a biblioteca…');
    return load().then(function () {
      if (s.closed) return s;
      show(start, true); s.say(''); return s;
    }, function (error) {
      if (s.closed) return s;
      show(start, true); s.say((error && error.message) || 'Não foi possível ler a biblioteca. Tente de novo.', true);
      return s;
    });
  }

  var api = {
    configure: configure, register: register, open: open, screen: screen, choose: choose, editItems: editItems,
    chooseDisplay: chooseDisplay, call: call, write: write, load: load, adopt: adopt, settle: settle, snapshot: snapshot, subscribe: subscribe, rows: rows, findGame: findGame, registration: registration,
    inLibrary: inLibrary, statusOf: statusOf, afterChange: afterChange, formatTime: formatTime, wallpaperCaption: wallpaperCaption, sourceHost: sourceHost,
    safeImage: safeImage, make: make, leaf: leaf, parent: parent, sameFile: sameFile, sound: sound, limitFor: limitFor, joinItems: joinItems, splitItems: splitItems,
    MAX_ITEMS: MAX_ITEMS, MAX_TOTAL: MAX_TOTAL,
    get config() { return cfg; }, get shell() { return shell; }, get tabs() { return tabs.slice(); }
  };
  return api;
}());
if (typeof window !== 'undefined') window.SPCentral = SPCentral;
