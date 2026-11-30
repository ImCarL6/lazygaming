/* Teclado virtual do launcher no PC (spec do controle, 3.4). Só no PC; a TV mantém o teclado da Samsung.
   Carregado sob demanda depois de ui-stack.js e ui-controls.js. O campo é desenhado pelo componente (nunca um <input> em foco),
   para as setas continuarem a mover as teclas. Não há modo de senha: senha, UAC e login nunca passam por aqui.
   SPKeyboard.open({ title, value, mode: 'text'|'search'|'number'|'multiline', maxLength, suggestions, validate, search, onPick,
   doneLabel, placeholder, origin, allowNegative, decimal, min, max }) devolve o texto, ou null se a pessoa cancelar. */
var SPKeyboard = (function () {
  'use strict';
  var Ui = SPUi, UNITS = 40, active = null;

  // ---- Caracteres: emoji e letra acentuada contam como um só --------------------------------------------------------
  function isExtender(cp) {
    return (cp >= 0x300 && cp <= 0x36F) || (cp >= 0x1AB0 && cp <= 0x1AFF) || (cp >= 0x1DC0 && cp <= 0x1DFF) || (cp >= 0x20D0 && cp <= 0x20FF)
      || (cp >= 0xFE00 && cp <= 0xFE0F) || (cp >= 0x1F3FB && cp <= 0x1F3FF) || (cp >= 0xE0020 && cp <= 0xE007F) || cp === 0x200C;
  }
  function isRegional(cp) { return cp >= 0x1F1E6 && cp <= 0x1F1FF; }
  // Plano B para ambientes sem Intl.Segmenter: junta marcas combinantes, variações, tons de pele, ZWJ, bandeiras e CRLF.
  function manualGraphemes(text) {
    var result = [], i = 0;
    while (i < text.length) {
      var start = i, cp = text.codePointAt(i); i += cp > 0xFFFF ? 2 : 1;
      if (cp === 13 && text.charCodeAt(i) === 10) { i++; result.push(text.slice(start, i)); continue; }
      if (isRegional(cp) && i < text.length && isRegional(text.codePointAt(i))) i += 2;
      for (;;) {
        if (i >= text.length) break;
        var next = text.codePointAt(i);
        if (isExtender(next)) { i += next > 0xFFFF ? 2 : 1; continue; }
        if (next === 0x200D && i + 1 < text.length) { var joined = text.codePointAt(i + 1); i += 1 + (joined > 0xFFFF ? 2 : 1); continue; }
        break;
      }
      result.push(text.slice(start, i));
    }
    return result;
  }
  var segmenter = null;
  function graphemes(text, forceManual) {
    text = String(text);
    if (!forceManual && typeof Intl !== 'undefined' && Intl.Segmenter) {
      try {
        segmenter = segmenter || new Intl.Segmenter('pt-BR', { granularity: 'grapheme' });
        return Array.from(segmenter.segment(text), function (part) { return part.segment; });
      } catch (_) { }
    }
    return manualGraphemes(text);
  }
  // Índice (em unidades UTF-16) do início do caractere anterior e do fim do seguinte ao cursor.
  function stepForward(text, index, manual) {
    var position = 0, parts = graphemes(text, manual);
    for (var i = 0; i < parts.length; i++) { var end = position + parts[i].length; if (end > index) return end; position = end; }
    return text.length;
  }
  function backward(text, index, manual) {
    if (index <= 0) return 0;
    var position = 0, parts = graphemes(text, manual);
    for (var i = 0; i < parts.length; i++) { var end = position + parts[i].length; if (index <= end) return position; position = end; }
    return Math.min(index, text.length);
  }

  // ---- Teclas -------------------------------------------------------------------------------------------------------
  var LETTERS = [['1', '2', '3', '4', '5', '6', '7', '8', '9', '0'], ['q', 'w', 'e', 'r', 't', 'y', 'u', 'i', 'o', 'p'], ['a', 's', 'd', 'f', 'g', 'h', 'j', 'k', 'l', 'ç'], ['z', 'x', 'c', 'v', 'b', 'n', 'm', ',', '.', '-']];
  var SYMBOLS = [['!', '?', '@', '#', '$', '%', '&', '*', '(', ')'], ['+', '=', '/', '\\', ':', ';', '"', "'", '_', '~'], ['<', '>', '[', ']', '{', '}', '|', '^', '`', '€'], ['¡', '¿', '«', '»', '·', '…', '°', '§', 'ª', 'º']];
  var ACCENTS = [['á', 'à', 'â', 'ã', 'ä', 'é', 'è', 'ê', 'ë', 'í'], ['ì', 'î', 'ï', 'ó', 'ò', 'ô', 'õ', 'ö', 'ú', 'ù'], ['û', 'ü', 'ç', 'ñ', 'ý', 'ÿ', 'ß', 'æ', 'œ', 'ø'], ['å', 'ð', 'þ', 'š', 'ž', 'č', 'ł', 'đ', 'ō', 'ū']];
  var LAYERS = { letters: LETTERS, symbols: SYMBOLS, accents: ACCENTS };

  function upper(ch) { return ch === 'ß' ? 'ẞ' : ch.toUpperCase(); }
  function isLetter(ch) { return ch.toLowerCase() !== ch.toUpperCase() || ch === 'ß'; }

  function gridFor(options, layerName, shift) {
    var mode = options.mode, rows = [], x;
    function place(keys) { x = 0; keys.forEach(function (k) { k.x = x; x += k.w; }); return keys; }
    function chars(source, count) { return source.map(function (ch) { var shown = shift && isLetter(ch) ? upper(ch) : ch; return { id: 'c:' + ch, type: 'char', label: shown, value: shown, w: UNITS / count }; }); }
    if (mode === 'number') {
      [['1', '2', '3'], ['4', '5', '6'], ['7', '8', '9']].forEach(function (r) { rows.push(place(r.map(function (ch) { return { id: 'c:' + ch, type: 'char', label: ch, value: ch, w: UNITS / 3 }; }))); });
      var last = [];
      if (options.allowNegative) last.push({ id: 'c:-', type: 'char', label: '-', value: '-' });
      last.push({ id: 'c:0', type: 'char', label: '0', value: '0' });
      if (options.decimal) last.push({ id: 'c:.', type: 'char', label: ',', value: '.' });
      last.forEach(function (k) { k.w = UNITS / last.length; }); rows.push(place(last));
      rows.push(place([{ id: 'a:backspace', type: 'action', action: 'backspace', label: 'Apagar', w: UNITS / 2 }, { id: 'a:done', type: 'action', action: 'done', label: options.doneLabel || 'Concluir', w: UNITS / 2 }]));
      return rows;
    }
    LAYERS[layerName].forEach(function (r) { rows.push(place(chars(r, r.length))); });
    var multiline = mode === 'multiline';
    // Linha de ações: todo atalho do controle (maiúsculas, símbolos, acentos, cursor, espaço, apagar, concluir) também é uma tecla,
    // então direções, confirmar e voltar bastam para digitar, mesmo com algum botão reservado por um atalho.
    var actions = [
      { id: 'a:shift', type: 'action', action: 'shift', label: 'Maiúsc.', w: multiline ? 4 : 5 },
      { id: 'a:symbols', type: 'action', action: 'symbols', label: layerName === 'symbols' ? 'abc' : '#+=', w: multiline ? 4 : 5 },
      { id: 'a:accents', type: 'action', action: 'accents', label: layerName === 'accents' ? 'abc' : 'áãé', w: multiline ? 4 : 5 },
      { id: 'a:left', type: 'action', action: 'cursorLeft', label: '◀', w: 3 },
      { id: 'a:space', type: 'action', action: 'space', label: 'Espaço', w: multiline ? 6 : 8 },
      { id: 'a:right', type: 'action', action: 'cursorRight', label: '▶', w: 3 }];
    if (multiline) actions.push({ id: 'a:newline', type: 'action', action: 'newline', label: 'Nova linha', w: 5 });
    actions.push({ id: 'a:backspace', type: 'action', action: 'backspace', label: 'Apagar', w: 5 });
    actions.push({ id: 'a:done', type: 'action', action: 'done', label: options.doneLabel || (mode === 'search' ? 'Buscar' : 'Concluir'), w: 6 });
    rows.push(place(actions));
    return rows;
  }

  // ---- Modelo: texto, cursor, camadas e movimento entre as teclas; sem DOM, por isso é testável por inteiro ----------
  function createModel(options) {
    options = options || {};
    var mode = options.mode || 'text';
    var model = { mode: mode, value: String(options.value || ''), shift: 0, layer: 'letters', error: '', state: '', suggestions: [], results: [], manual: !!options.manualSegments };
    var maxLength = options.maxLength > 0 ? options.maxLength : (mode === 'multiline' ? 500 : mode === 'number' ? 12 : 120);
    model.maxLength = maxLength; model.initial = model.value; model.cursor = model.value.length;
    model.focus = { zone: 'grid', row: mode === 'number' ? 1 : 1, item: 0 }; model.desiredX = 2;
    var gridCache = null;
    function grid() { return gridCache || (gridCache = gridFor(options, model.layer, model.shift > 0)); }
    function invalidate() { gridCache = null; }
    function suggestionItems() {
      var raw = typeof options.suggestions === 'function' ? options.suggestions(model.value) : options.suggestions;
      raw = (raw || []).filter(function (s) { return s && s !== model.value && s.length <= maxLength; }).slice(0, 6);
      var step = raw.length ? UNITS / raw.length : UNITS;
      return raw.map(function (s, i) { return { id: 's:' + i, type: 'suggest', label: s, value: s, x: i * step, w: step }; });
    }
    function rowsOf(zone) {
      if (zone === 'sugg') return model.suggestions.length ? [model.suggestions] : [];
      if (zone === 'result') return model.results.map(function (r, i) { return [{ id: 'r:' + i, type: 'result', label: r.label, item: r.item, x: 0, w: UNITS }]; });
      return grid();
    }
    function sequence() {
      var seq = [];
      rowsOf('sugg').forEach(function (r, i) { seq.push({ zone: 'sugg', row: i }); });
      rowsOf('result').forEach(function (r, i) { seq.push({ zone: 'result', row: i }); });
      grid().forEach(function (r, i) { seq.push({ zone: 'grid', row: i }); });
      return seq;
    }
    function rowItems(f) { var rows = rowsOf(f.zone); return rows[f.row] || []; }
    function pickItem(items, x) {
      var best = 0, bestDistance = Infinity;
      items.forEach(function (it, i) {
        if (x >= it.x && x < it.x + it.w) { best = i; bestDistance = -1; return; }
        if (bestDistance === -1) return;
        var d = Math.min(Math.abs(x - it.x), Math.abs(x - (it.x + it.w)));
        if (d < bestDistance) { bestDistance = d; best = i; }
      });
      return best;
    }
    function center(item) { return item.x + item.w / 2; }
    function normalizeFocus() {
      var seq = sequence(), f = model.focus;
      if (!rowsOf(f.zone)[f.row]) { model.focus = { zone: 'grid', row: Math.min(grid().length - 1, 1), item: 0 }; f = model.focus; f.item = pickItem(rowItems(f), model.desiredX); }
      var items = rowItems(f); if (f.item >= items.length) f.item = items.length - 1;
      if (f.zone === 'grid') f.item = pickItem(items, model.desiredX);
      return seq;
    }
    model.focused = function () {
      var f = model.focus, item = rowItems(f)[f.item];
      return item ? Object.assign({ zone: f.zone, row: f.row, index: f.item }, item) : null;
    };
    model.layout = function () { return { grid: grid(), suggestions: rowsOf('sugg')[0] || [], results: rowsOf('result') }; };
    model.grid = grid;
    model.refreshAssist = function () {
      model.suggestions = suggestionItems(); normalizeFocus();
    };
    // Movimento: vertical preserva a coluna e para nas bordas; horizontal dá a volta só dentro da grade.
    model.move = function (keyCode) {
      var seq = normalizeFocus(), f = model.focus, items = rowItems(f);
      if (keyCode === 37 || keyCode === 39) {
        var step = keyCode === 37 ? -1 : 1, next = f.item + step;
        if (next < 0 || next >= items.length) { if (f.zone === 'grid') next = (next + items.length) % items.length; else next = f.item; }
        f.item = next; model.desiredX = center(items[next]); return true;
      }
      var position = -1;
      seq.forEach(function (s, i) { if (s.zone === f.zone && s.row === f.row) position = i; });
      var target = seq[Math.max(0, Math.min(seq.length - 1, position + (keyCode === 38 ? -1 : 1)))];
      model.focus = { zone: target.zone, row: target.row, item: 0 };
      model.focus.item = pickItem(rowItems(model.focus), model.desiredX);
      return true;
    };
    model.moveTo = function (id) {
      var found = false;
      sequence().forEach(function (s) { rowsOf(s.zone)[s.row].forEach(function (it, i) { if (it.id === id && !found) { found = true; model.focus = { zone: s.zone, row: s.row, item: i }; model.desiredX = center(it); } }); });
      return found;
    };

    // Texto
    function allowed(next) {
      if (mode === 'number') {
        var pattern = options.decimal ? (options.allowNegative ? /^-?\d*\.?\d*$/ : /^\d*\.?\d*$/) : (options.allowNegative ? /^-?\d*$/ : /^\d*$/);
        return pattern.test(next);
      }
      return true;
    }
    function clean(text) {
      text = String(text).replace(/\r\n?/g, '\n');
      // Sem caracteres de controle (o servidor também recusa); nova linha só no modo multilinha.
      return text.replace(mode === 'multiline' ? /[\u0000-\u0009\u000B-\u001F\u007F]/g : /[\u0000-\u001F\u007F]/g, '');
    }
    model.insert = function (text) {
      text = clean(text); if (!text) return false;
      var next = model.value.slice(0, model.cursor) + text + model.value.slice(model.cursor);
      if (next.length > maxLength) { model.error = 'Limite de ' + maxLength + ' caracteres.'; return false; }
      if (!allowed(next)) return false;
      model.value = next; model.cursor += text.length; model.error = ''; model.refreshAssist(); return true;
    };
    // Cola o que couber, sem cortar um caractere ao meio.
    model.paste = function (text) {
      text = clean(text); if (!text) return false;
      var room = maxLength - model.value.length, accepted = '';
      graphemes(text, model.manual).some(function (g) { if (accepted.length + g.length > room) return true; accepted += g; return false; });
      var ok = accepted && model.insert(accepted);
      if (accepted.length < text.length) model.error = 'Limite de ' + maxLength + ' caracteres.';
      return !!ok;
    };
    model.backspace = function () {
      if (model.cursor <= 0) return false;
      var start = backward(model.value, model.cursor, model.manual);
      model.value = model.value.slice(0, start) + model.value.slice(model.cursor); model.cursor = start; model.error = ''; model.refreshAssist(); return true;
    };
    model.deleteForward = function () {
      if (model.cursor >= model.value.length) return false;
      var end = stepForward(model.value, model.cursor, model.manual);
      model.value = model.value.slice(0, model.cursor) + model.value.slice(end); model.error = ''; model.refreshAssist(); return true;
    };
    model.moveCursor = function (step) {
      var next = step < 0 ? backward(model.value, model.cursor, model.manual) : stepForward(model.value, model.cursor, model.manual);
      var moved = next !== model.cursor; model.cursor = next; return moved;
    };
    model.cursorTo = function (index) { model.cursor = index <= 0 ? 0 : Math.min(model.value.length, index); };
    model.setValue = function (text) {
      // Corta por grafema, como o colar: slice(0, maxLength) podia partir um emoji ao meio.
      var cut = '';
      graphemes(String(text), model.manual).some(function (g) { if (cut.length + g.length > maxLength) return true; cut += g; return false; });
      model.value = cut; model.cursor = model.value.length; model.refreshAssist(); };
    model.changed = function () { return model.value !== model.initial; };
    model.cycleShift = function () { model.shift = (model.shift + 1) % 3; invalidate(); return true; };
    model.setLayer = function (name) {
      if (mode === 'number') return false;
      model.layer = model.layer === name ? 'letters' : name; invalidate(); normalizeFocus(); return true;
    };
    // Tecla de caractere: aplica Maiúsculas (uma letra, ou fixo) e volta das letras acentuadas depois de uma.
    model.typeKey = function (item) {
      var ok = model.insert(item.value);
      if (ok) {
        if (model.shift === 1) { model.shift = 0; invalidate(); }
        if (model.layer === 'accents') { model.layer = 'letters'; invalidate(); }
        normalizeFocus();
      }
      return ok;
    };
    model.validate = function () {
      var value = model.value;
      if (mode === 'number') {
        if (value === '' || value === '-' || value === '.' || value === '-.') return 'Digite um número.';
        var number = Number(value);
        if (options.min !== undefined && number < options.min) return 'O mínimo é ' + options.min + '.';
        if (options.max !== undefined && number > options.max) return 'O máximo é ' + options.max + '.';
      }
      if (options.validate) { var verdict = options.validate(value); if (typeof verdict === 'string' && verdict) return verdict; if (verdict === false) return 'Valor inválido.'; }
      return '';
    };
    model.suggestions = suggestionItems();
    return model;
  }

  // ---- Janela -------------------------------------------------------------------------------------------------------
  function make(tag, className, text) { var n = document.createElement(tag); if (className) n.className = className; if (text !== undefined) n.textContent = text; return n; }

  function open(options) {
    options = options || {};
    if (active) return Promise.resolve(null); // uma só janela por vez
    var model = createModel(options), mode = model.mode;
    return new Promise(function (resolve) {
      var root = make('div', 'kb-root'), box = make('div', 'kb-box'), handle = null, closed = false, ticket = 0, timer = 0, picked = null;
      root.setAttribute('role', 'dialog'); root.setAttribute('aria-modal', 'true'); root.setAttribute('aria-label', options.title || 'Teclado');
      var title = make('h2', 'kb-title', options.title || ''), field = make('div', 'kb-field'), pre = make('span', 'kb-before'), caret = make('span', 'kb-caret', ''), post = make('span', 'kb-after'), hint = make('span', 'kb-placeholder', options.placeholder || '');
      field.setAttribute('data-scroll', ''); field.setAttribute('aria-live', 'polite'); if (mode === 'multiline') field.classList.add('multiline');
      field.appendChild(pre); field.appendChild(caret); field.appendChild(post); field.appendChild(hint);
      var meta = make('div', 'kb-meta'), count = make('span', 'kb-count'), error = make('span', 'kb-error'), stateNote = make('span', 'kb-state');
      error.setAttribute('role', 'status'); meta.appendChild(stateNote); meta.appendChild(error); meta.appendChild(count);
      var sugg = make('div', 'kb-sugg'), results = make('div', 'kb-results'), gridBox = make('div', 'kb-grid');
      results.setAttribute('data-scroll', ''); results.setAttribute('role', 'listbox');
      var foot = Ui.footer([]);
      [title, field, meta, sugg, results, gridBox, foot.el].forEach(function (n) { box.appendChild(n); }); root.appendChild(box);
      var controller = { model: model, root: root, field: field };

      function paint() {
        pre.textContent = model.value.slice(0, model.cursor); post.textContent = model.value.slice(model.cursor); caret.textContent = '';
        hint.hidden = !!model.value; field.classList.toggle('empty', !model.value);
        count.textContent = mode === 'number' && options.hideCount ? '' : model.value.length + ' / ' + model.maxLength;
        count.classList.toggle('near-limit', model.value.length >= model.maxLength * 0.9);
        error.textContent = model.error; stateNote.textContent = model.state;
        sugg.textContent = ''; model.layout().suggestions.forEach(function (item) {
          var chip = make('button', 'kb-chip', item.label); chip.tabIndex = -1; chip.setAttribute('data-kb', item.id); chip.onmousedown = function (e) { e.preventDefault(); };
          chip.onclick = function () { model.moveTo(item.id); press(); }; sugg.appendChild(chip);
        });
        sugg.hidden = !model.suggestions.length;
        results.textContent = ''; model.layout().results.forEach(function (row) {
          var item = row[0], b = make('button', 'kb-result', item.label); b.tabIndex = -1; b.setAttribute('data-kb', item.id); b.setAttribute('role', 'option'); b.onmousedown = function (e) { e.preventDefault(); };
          b.onclick = function () { model.moveTo(item.id); press(); }; results.appendChild(b);
        });
        results.hidden = !model.results.length;
        gridBox.textContent = '';
        model.grid().forEach(function (row, r) {
          var line = make('div', 'kb-row');
          row.forEach(function (key) {
            var b = make('button', 'kb-key ' + key.type + (key.action ? ' ' + key.action : ''), key.label); b.tabIndex = -1; b.setAttribute('data-kb', key.id);
            b.style.flexGrow = String(key.w); b.setAttribute('aria-label', key.label);
            if (key.action === 'shift') { b.classList.toggle('on', model.shift > 0); b.classList.toggle('locked', model.shift === 2); b.setAttribute('aria-pressed', String(model.shift > 0)); }
            if (key.action === 'symbols') b.classList.toggle('on', model.layer === 'symbols');
            if (key.action === 'accents') b.classList.toggle('on', model.layer === 'accents');
            b.onmousedown = function (e) { e.preventDefault(); }; // não rouba o foco do controle
            b.onclick = function () { model.moveTo(key.id); press(); };
            line.appendChild(b);
          });
          gridBox.appendChild(line);
        });
        markFocus();
      }
      function markFocus() {
        var current = model.focused(), nodes = root.querySelectorAll('[data-kb]'), target = null;
        Array.prototype.forEach.call(nodes, function (n) { var on = !!current && n.getAttribute('data-kb') === current.id; n.classList.toggle('kb-focus', on); if (on) target = n; });
        if (target) { var scroller = target.closest && target.closest('[data-scroll]'); if (scroller) Ui.scrollInto(target, scroller, 6); }
      }
      function limitSound() { Ui.config.sound('back'); }
      function typed(ok) { if (!ok && model.error) limitSound(); paint(); if (ok) scheduleSearch(); return true; }

      // Busca: espera ~450 ms sem digitar; resposta de uma busca antiga nunca substitui a mais recente.
      function scheduleSearch() {
        if (!options.search) return;
        ticket++; clearTimeout(timer); var mine = ticket, query = model.value.trim();
        if (query.length < (options.minSearch || 2)) { model.results = []; model.state = ''; paintAssist(); return; }
        model.state = 'Buscando…'; paintAssist();
        timer = setTimeout(function () {
          new Promise(function (resolve) { resolve(options.search(query)); }).then(function (found) {
            if (closed || mine !== ticket) return;
            model.results = (found || []).slice(0, options.maxResults || 8).map(function (item) { return { label: item.label || item.name || String(item.id), item: item }; });
            model.state = model.results.length ? (options.resultsNote || 'Escolha o jogo para atribuir os metadados.') : (options.emptyNote || 'Nenhum resultado. Tente outro nome.');
            paintAssist();
          }).catch(function (e) { if (closed || mine !== ticket) return; model.results = []; model.state = e && e.message ? e.message : 'Não foi possível buscar.'; paintAssist(); });
        }, options.searchDelay === undefined ? 450 : options.searchDelay);
      }
      function paintAssist() { var keep = model.focused(); paint(); if (keep && !model.focused()) markFocus(); }

      function finish(value, item) {
        if (closed) return; closed = true; ticket++; clearTimeout(timer); picked = item || null;
        if (typeof document !== 'undefined' && document.removeEventListener) document.removeEventListener('paste', onPaste);
        active = null; if (handle) handle.close(value);
      }
      function done() {
        var problem = model.validate();
        if (problem) { model.error = problem; limitSound(); paint(); return; }
        finish(model.value);
      }
      function cancel() { finish(null); }
      function requestBack() {
        if (!model.changed()) { cancel(); return; }
        // Texto alterado: nunca descartar sem perguntar. Voltar na pergunta mantém a edição.
        Ui.confirm({ title: 'Descartar as alterações?', message: 'O texto que você digitou não será salvo.', confirmLabel: 'Descartar', cancelLabel: 'Continuar editando', danger: true }).then(function (discard) { if (discard) cancel(); });
      }
      function act(item) {
        if (!item) return true;
        switch (item.type) {
          case 'char': return typed(model.typeKey(item));
          case 'suggest': model.setValue(item.value); model.state = ''; paint(); scheduleSearch(); return true;
          case 'result': finish(model.value, item.item); return true;
        }
        switch (item.action) {
          case 'space': return typed(model.insert(' '));
          case 'newline': return typed(model.insert('\n'));
          case 'backspace': return typed(model.backspace());
          case 'cursorLeft': model.moveCursor(-1); paint(); return true;
          case 'cursorRight': model.moveCursor(1); paint(); return true;
          case 'shift': model.cycleShift(); paint(); return true;
          case 'symbols': model.setLayer('symbols'); paint(); return true;
          case 'accents': model.setLayer('accents'); paint(); return true;
          case 'done': done(); return true;
        }
        return true;
      }
      function press() { Ui.config.sound('confirm'); return act(model.focused()); }

      // Botões do controle (códigos 1001 a 1007) e teclado físico. O botão superior (1001) vira espaço e chega aqui antes do volume.
      function onKey(event) {
        var k = event.keyCode, physical = !event.controller;
        if (event.isComposing || k === 229 || event.key === 'Dead' || event.key === 'Process') return true;
        if (k === 1001) { if (!event.repeat) typed(model.insert(' ')); return true; }
        if (k === 1002) return typed(model.backspace());
        if (k === 1003) { model.moveCursor(-1); paint(); return true; }
        if (k === 1004) { model.moveCursor(1); paint(); return true; }
        if (k === 1005) { if (!event.repeat) { model.cycleShift(); paint(); } return true; }
        if (k === 1006) { if (!event.repeat) { model.setLayer('symbols'); paint(); } return true; }
        if (k === 1007) { if (!event.repeat) done(); return true; }
        if (k === 10009 || event.key === 'Escape') { if (!event.repeat) requestBack(); return true; }
        if (physical) {
          // Teclado físico: o texto entra direto; setas continuam movendo as teclas virtuais (Ctrl+setas move o cursor).
          var key = event.key;
          if (k === 13) { if (event.repeat) return true; if (mode === 'multiline' && !event.ctrlKey) return typed(model.insert('\n')); done(); return true; }
          if (key === 'Backspace') return typed(model.backspace());
          if (key === 'Delete') return typed(model.deleteForward());
          if (key === 'Home') { model.cursorTo(0); paint(); return true; }
          if (key === 'End') { model.cursorTo(model.value.length); paint(); return true; }
          if ((k === 37 || k === 39) && (event.ctrlKey || event.altKey)) { model.moveCursor(k === 37 ? -1 : 1); paint(); return true; }
          if ((event.ctrlKey || event.metaKey) && !event.altKey) {
            if (/^v$/i.test(key || '') && typeof navigator !== 'undefined' && navigator.clipboard && navigator.clipboard.readText) {
              navigator.clipboard.readText().then(function (text) { if (!closed) { model.paste(text); paint(); scheduleSearch(); } }).catch(function () { });
            }
            return true;
          }
          if (key && graphemes(key, model.manual).length === 1 && key.length <= 11 && key !== ' ') return typed(model.insert(key));
          if (key === ' ') return typed(model.insert(' '));
        }
        if (k === 13) { if (!event.repeat) press(); return true; }
        if (k >= 37 && k <= 40) { var before = model.focused(); model.move(k); paint(); if (!before || before.id !== (model.focused() || {}).id) Ui.config.sound('move'); return true; }
        return true;
      }
      function onPaste(event) {
        var data = event.clipboardData && event.clipboardData.getData ? event.clipboardData.getData('text') : '';
        if (event.preventDefault) event.preventDefault();
        if (model.paste(data)) { paint(); scheduleSearch(); } else paint();
      }
      if (typeof document !== 'undefined' && document.addEventListener) document.addEventListener('paste', onPaste);

      foot.set([
        { pad: 'confirm', label: 'Digitar', onClick: function () { press(); } },
        { pad: 'action1', label: 'Apagar', onClick: function () { typed(model.backspace()); } },
        { pad: 'top', label: 'Espaço', onClick: function () { typed(model.insert(' ')); } },
        { pad: 'l1', label: 'Cursor ◀', onClick: function () { model.moveCursor(-1); paint(); } },
        { pad: 'r1', label: 'Cursor ▶', onClick: function () { model.moveCursor(1); paint(); } },
        { pad: 'l2', label: 'Maiúsc.', onClick: function () { model.cycleShift(); paint(); } },
        { pad: 'r2', label: 'Símbolos', onClick: function () { model.setLayer('symbols'); paint(); } },
        { pad: 'menu', label: options.doneLabel || (mode === 'search' ? 'Buscar' : 'Concluir'), onClick: function () { done(); } },
        { pad: 'back', label: 'Voltar', onClick: function () { requestBack(); } }]);

      var host = Ui.config.host(); if (host) host.appendChild(root);
      paint();
      controller.press = press; controller.act = act; controller.done = done; controller.cancel = cancel; controller.requestBack = requestBack; controller.paint = paint;
      controller.handleKey = onKey;
      active = controller;
      handle = Ui.push({
        root: root, id: 'keyboard', volumeKey: true, origin: options.origin,
        onKey: onKey,
        onClose: function (result) {
          closed = true; clearTimeout(timer); ticket++; active = null;
          if (typeof document !== 'undefined' && document.removeEventListener) document.removeEventListener('paste', onPaste);
          if (root.parentNode && root.parentNode.removeChild) root.parentNode.removeChild(root);
          resolve(result === undefined ? null : result);
          if (picked && options.onPick) { var item = picked; picked = null; options.onPick(item, result === undefined ? '' : result); }
        }
      });
    });
  }

  return { open: open, createModel: createModel, graphemes: graphemes, manualGraphemes: manualGraphemes, gridFor: gridFor,
    get active() { return active; } };
}());
if (typeof window !== 'undefined') window.SPKeyboard = SPKeyboard;
