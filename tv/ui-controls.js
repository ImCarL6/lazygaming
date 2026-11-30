/* Componentes de tela para o controle (spec do controle, fase 1): lista de opções, liga/desliga, ajuste numérico,
   confirmação e rodapé de botões. Tudo é feito com botões (nada de select/checkbox nativos), então direções, confirmar e voltar bastam.
   Carregado sob demanda no PC depois de ui-stack.js. */
(function () {
  'use strict';
  var Ui = SPUi;
  function make(tag, className, text) {
    var node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined) node.textContent = text;
    return node;
  }
  function clamp(value, low, high) { return Math.max(low, Math.min(high, value)); }
  function fire(event) { if (event && event.preventDefault) event.preventDefault(); }

  // ---- Lista de opções ---------------------------------------------------------------------------------------------
  // Mantém a posição pelo id do item, não pelo índice: se os dados mudam, o foco continua no mesmo item
  // (ou no vizinho mais próximo, se ele sumiu). Nas bordas o foco para.
  function list(options) {
    options = options || {};
    var items = [], selectedId = options.selectedId !== undefined ? options.selectedId : null, pageSize = options.pageSize || 5;
    var el = make('div', 'ui-list'); el.setAttribute('role', 'listbox'); el.setAttribute('data-scroll', ''); el.tabIndex = -1;
    if (options.ariaLabel) el.setAttribute('aria-label', options.ariaLabel);
    function index() { for (var i = 0; i < items.length; i++) if (items[i].id === selectedId) return i; return -1; }
    function enabledNear(position, step) {
      for (var i = position; i >= 0 && i < items.length; i += step) if (!items[i].disabled) return i;
      return -1;
    }
    function render() {
      el.textContent = '';
      items.forEach(function (item) {
        var b = make('button', 'ui-option' + (item.checked ? ' checked' : '') + (item.id === selectedId ? ' selected' : ''));
        b.setAttribute('role', 'option'); b.setAttribute('data-item', String(item.id)); b.tabIndex = -1;
        b.setAttribute('aria-selected', String(item.id === selectedId)); b.disabled = !!item.disabled;
        b.appendChild(make('span', 'ui-option-label', item.label));
        if (item.hint) b.appendChild(make('span', 'ui-option-hint', item.hint));
        b.onclick = function () { api.select(item.id, true); if (options.onPick) options.onPick(item); };
        el.appendChild(b);
      });
    }
    function buttonFor(id) { var found = null; Array.prototype.forEach.call(el.querySelectorAll('button'), function (b) { if (b.getAttribute('data-item') === String(id)) found = b; }); return found; }
    var api = {
      el: el,
      setItems: function (next) {
        var old = items, before = index(), previous = selectedId;
        items = (next || []).slice();
        function alive(id) { for (var i = 0; i < items.length; i++) if (items[i].id === id && !items[i].disabled) return true; return false; }
        if (!alive(previous)) {
          // O item sumiu: vai ao vizinho que continua na lista (o seguinte, senão o anterior); nunca a um índice qualquer.
          var found = null, i;
          for (i = before + 1; i < old.length && found === null; i++) if (alive(old[i].id)) found = old[i].id;
          for (i = before - 1; i >= 0 && found === null; i--) if (alive(old[i].id)) found = old[i].id;
          if (found === null) { var first = enabledNear(0, 1); found = first === -1 ? null : items[first].id; }
          selectedId = found;
        }
        render();
        if (selectedId !== null && api.focused) api.select(selectedId, true);
      },
      items: function () { return items.slice(); },
      selected: function () { var i = index(); return i === -1 ? null : items[i]; },
      select: function (id, focus) {
        selectedId = id;
        Array.prototype.forEach.call(el.querySelectorAll('button'), function (b) {
          var on = b.getAttribute('data-item') === String(id);
          b.classList.toggle('selected', on);
          b.setAttribute('aria-selected', String(on));
        });
        var b = buttonFor(id);
        if (b && focus !== false) { api.focused = true; Ui.config.focus(b); Ui.scrollInto(b, el); }
        if (b && options.onMove) options.onMove(items[index()]);
      },
      focused: false,
      focus: function () { api.select(selectedId !== null ? selectedId : (items[enabledNear(0, 1)] || {}).id, true); },
      move: function (step) {
        var position = index(); if (position === -1) { api.focus(); return true; }
        var direction = step < 0 ? -1 : 1, target = clamp(position + step, 0, items.length - 1);
        // Salta itens desativados; se o salto passar do fim, para no último item possível.
        var next = enabledNear(target, direction); if (next === -1) next = enabledNear(target, -direction);
        if (next !== -1 && next !== position) api.select(items[next].id, true);
        return true;
      },
      // Direções movem, confirmar escolhe. L1/R1 pulam uma página; L2/R2 vão ao início e ao fim.
      handleKey: function (event) {
        var k = event.keyCode;
        if (k === 38) return api.move(-1);
        if (k === 40) return api.move(1);
        if (k === 1003) return api.move(-pageSize);
        if (k === 1004) return api.move(pageSize);
        if (k === 1005) { var first = enabledNear(0, 1); if (first !== -1) api.select(items[first].id, true); return true; }
        if (k === 1006) { var last = enabledNear(items.length - 1, -1); if (last !== -1) api.select(items[last].id, true); return true; }
        if (k === 13) { fire(event); var item = api.selected(); if (item && !event.repeat && options.onPick) options.onPick(item); return true; }
        return false;
      }
    };
    return api;
  }

  // ---- Liga/desliga ------------------------------------------------------------------------------------------------
  function toggle(options) {
    options = options || {};
    var value = !!options.value;
    var el = make('button', 'ui-toggle'); el.setAttribute('role', 'switch'); el.tabIndex = -1;
    var name = make('span', 'ui-toggle-label', options.label || ''), state = make('span', 'ui-toggle-state', '');
    el.appendChild(name); el.appendChild(state);
    function paint() { el.setAttribute('aria-checked', String(value)); state.textContent = value ? (options.onLabel || 'Ligado') : (options.offLabel || 'Desligado'); el.classList.toggle('on', value); }
    function set(next, silent) { next = !!next; if (next === value) return; value = next; paint(); if (!silent && options.onChange) options.onChange(value); }
    el.onclick = function () { set(!value); };
    paint();
    return { el: el, get: function () { return value; }, set: set,
      // Esquerda desliga, direita liga, confirmar alterna. As direções só agem nele quando o foco está nele.
      handleKey: function (event) {
        if (event.keyCode === 13) { fire(event); if (!event.repeat) set(!value); return true; }
        if (event.keyCode === 37) { set(false); return true; }
        if (event.keyCode === 39) { set(true); return true; }
        return false;
      } };
  }

  // ---- Ajuste numérico ---------------------------------------------------------------------------------------------
  function stepper(options) {
    options = options || {};
    var min = options.min === undefined ? 0 : options.min, max = options.max === undefined ? 100 : options.max, step = options.step || 1;
    var value = clamp(options.value === undefined ? min : options.value, min, max);
    var el = make('button', 'ui-stepper'); el.setAttribute('role', 'spinbutton'); el.tabIndex = -1;
    el.setAttribute('aria-valuemin', String(min)); el.setAttribute('aria-valuemax', String(max));
    var label = make('span', 'ui-stepper-label', options.label || ''), down = make('span', 'ui-stepper-down', '◀'), shown = make('span', 'ui-stepper-value', ''), up = make('span', 'ui-stepper-up', '▶');
    down.setAttribute('data-dir', '-1'); up.setAttribute('data-dir', '1');
    el.appendChild(label); el.appendChild(down); el.appendChild(shown); el.appendChild(up);
    function paint() {
      shown.textContent = options.format ? options.format(value) : String(value); el.setAttribute('aria-valuenow', String(value));
      el.classList.toggle('at-min', value <= min); el.classList.toggle('at-max', value >= max);
    }
    // Arredonda ao passo para não acumular erro de ponto flutuante (0,1 + 0,2).
    function set(next, silent) {
      next = clamp(Math.round(next / step) * step, min, max); next = Math.round(next * 1e6) / 1e6;
      if (next === value) return false; value = next; paint(); if (!silent && options.onChange) options.onChange(value); return true;
    }
    el.onclick = function (event) {
      var target = event && event.target && event.target.closest ? event.target.closest('[data-dir]') : null;
      if (target) set(value + step * Number(target.getAttribute('data-dir')));
    };
    paint();
    return { el: el, get: function () { return value; }, set: set,
      // Esquerda/direita ajustam (e repetem ao segurar). Confirmar não faz nada: o valor já vale.
      handleKey: function (event) {
        if (event.keyCode === 37) { set(value - step); return true; }
        if (event.keyCode === 39) { set(value + step); return true; }
        if (event.keyCode === 1003) { set(value - step * 5); return true; }
        if (event.keyCode === 1004) { set(value + step * 5); return true; }
        return false;
      } };
  }

  // ---- Rodapé de botões --------------------------------------------------------------------------------------------
  // actions: [{ pad: 'confirm'|'back'|'action1'|'top'|'l1'|'r1'|'l2'|'r2'|'menu'|'dpad', pad2 (opcional, um segundo símbolo), label, onClick }].
  // Os símbolos vêm de renderPadGlyphs, que já respeita o controle em uso e a troca confirmar/voltar.
  function footer(actions) {
    var el = make('div', 'ui-footer'); el.setAttribute('role', 'toolbar');
    function render(next) {
      el.textContent = '';
      (next || []).forEach(function (action) {
        // Todo atalho tem botão: clicar faz o mesmo que apertar o botão do controle.
        var b = make('button', 'ui-hint'); b.tabIndex = -1; b.type = 'button';
        var glyph = make('span', 'ui-hint-glyph'); glyph.setAttribute('data-pad', action.pad);
        b.appendChild(glyph);
        // Dois botões que fazem a mesma coisa (L1/R1 nas abas) viram um item só, com os dois símbolos.
        if (action.pad2) { var second = make('span', 'ui-hint-glyph'); second.setAttribute('data-pad', action.pad2); b.appendChild(second); }
        b.appendChild(make('span', 'ui-hint-label', action.label));
        if (action.disabled) b.disabled = true;
        b.onmousedown = function (event) { fire(event); };
        b.onclick = function () { if (action.onClick && !b.disabled) action.onClick(); };
        el.appendChild(b);
      });
      Ui.config.glyphs();
    }
    render(actions);
    return { el: el, set: render };
  }

  // ---- Confirmação -------------------------------------------------------------------------------------------------
  // Devolve uma promessa de true/false. O foco começa em "cancelar" (ação segura) a menos que se peça o contrário.
  function confirmDialog(options) {
    options = options || {};
    return new Promise(function (resolve) {
      var root = make('div', 'ui-confirm'); root.setAttribute('role', 'alertdialog'); root.setAttribute('aria-modal', 'true');
      var box = make('div', 'ui-confirm-box');
      box.appendChild(make('h2', 'ui-confirm-title', options.title || 'Confirmar'));
      if (options.message) box.appendChild(make('p', 'ui-confirm-message', options.message));
      var row = make('div', 'ui-confirm-actions');
      var no = make('button', 'ui-confirm-no', options.cancelLabel || 'Cancelar'), yes = make('button', 'ui-confirm-yes' + (options.danger ? ' danger' : ''), options.confirmLabel || 'Confirmar');
      no.tabIndex = yes.tabIndex = -1;
      row.appendChild(no); row.appendChild(yes); box.appendChild(row);
      var foot = footer([{ pad: 'confirm', label: 'Escolher', onClick: function () { var a = Ui.config.current(); if (a && a.click) a.click(); } }, { pad: 'back', label: options.cancelLabel || 'Cancelar', onClick: function () { finish(false); } }]);
      box.appendChild(foot.el); root.appendChild(box);
      var host = Ui.config.host(); if (host) host.appendChild(root);
      var done = false, handle;
      function finish(answer) { if (done) return; done = true; if (handle) handle.close(answer); resolve(answer); }
      no.onclick = function () { finish(false); }; yes.onclick = function () { finish(true); };
      handle = Ui.push({
        root: root, id: 'confirm', origin: options.origin !== undefined ? options.origin : Ui.config.current(),
        initialFocus: options.defaultConfirm ? yes : no,
        onKey: function (event) {
          var k = event.keyCode, active = Ui.config.current();
          if (k === 37 || k === 38) { Ui.config.focus(no); return true; }
          if (k === 39 || k === 40) { Ui.config.focus(yes); return true; }
          if (k === 13) { fire(event); if (!event.repeat) (active === yes ? yes : active === no ? no : (options.defaultConfirm ? yes : no)).click(); return true; }
          return false;
        },
        onBack: function () { done = true; resolve(false); return true; },
        onClose: function () { if (root.parentNode && root.parentNode.removeChild) root.parentNode.removeChild(root); else if (root.remove) root.remove(); }
      });
    });
  }

  Ui.list = list; Ui.toggle = toggle; Ui.stepper = stepper; Ui.footer = footer; Ui.confirm = confirmDialog;
}());
