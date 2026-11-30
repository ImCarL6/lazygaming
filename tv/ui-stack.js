/* Pilha de telas do launcher no PC (spec do controle, fase 1). Carregada sob demanda só na janela do PC; a TV não usa.
   A camada do topo recebe o botão primeiro e fica com o foco exclusivo: nada passa para as telas de baixo.
   As telas antigas continuam nas condições de handleRemoteNavigation; as novas entram aqui. */
var SPUi = (function () {
  'use strict';
  var layers = [];
  var cfg = {
    // O app liga estas funções ao foco real (focusControl/controllerFocus). Os padrões servem para teste e para uso isolado.
    focus: function (element) { if (element && element.focus) element.focus({ preventScroll: true }); },
    current: function () { return typeof document !== 'undefined' ? document.activeElement : null; },
    // true: a camada deixa o botão passar (volume rápido). O teclado fica com o botão superior, que vira espaço.
    yields: function (event, layer) { return event.keyCode === 1001 && !layer.volumeKey; },
    glyphs: function () { },
    sound: function () { },
    host: function () { return typeof document !== 'undefined' ? document.body : null; }
  };
  function configure(options) { Object.keys(options || {}).forEach(function (name) { cfg[name] = options[name]; }); }
  function isBack(event) { return event.keyCode === 10009 || event.key === 'Escape'; }
  function usable(element) { return !!element && element.isConnected !== false && !element.disabled && !element.hidden; }

  // Rola o contêiner até o item ficar inteiro à vista, com folga; vale para qualquer [data-scroll], .panel ou .dialog.
  function scrollInto(element, container, margin) {
    if (!element || !container || !element.getBoundingClientRect || !container.getBoundingClientRect) return;
    margin = margin === undefined ? 18 : margin;
    var item = element.getBoundingClientRect(), box = container.getBoundingClientRect();
    if (item.bottom > box.bottom - margin) container.scrollTop += item.bottom - box.bottom + margin;
    else if (item.top < box.top + margin) container.scrollTop -= box.top + margin - item.top;
  }

  function top() { return layers.length ? layers[layers.length - 1] : null; }
  function depth() { return layers.length; }

  // Abre uma camada. options: root, id, initialFocus (elemento ou função), origin, fallback, onKey, onBack, onClose,
  // volumeKey (recebe o botão superior), show (padrão: mostra root), hideOnClose (padrão: esconde o root ao fechar; false mantém).
  function push(options) {
    options = options || {};
    var layer = {
      id: options.id || '', root: options.root || null, onKey: options.onKey || null, onBack: options.onBack || null, onClose: options.onClose || null,
      volumeKey: !!options.volumeKey, hideOnClose: options.hideOnClose, fallback: options.fallback || null, closed: false, result: undefined,
      origin: options.origin !== undefined ? options.origin : cfg.current()
    };
    layers.push(layer);
    if (layer.root && options.show !== false) layer.root.hidden = false;
    var first = typeof options.initialFocus === 'function' ? options.initialFocus() : options.initialFocus;
    if (first) cfg.focus(first);
    cfg.glyphs();
    return { layer: layer, close: function (result) { return pop(layer, result); } };
  }

  // Fecha a camada (e as que estiverem acima dela). O foco volta ao item de onde ela foi aberta.
  function pop(layer, result) {
    var index = layers.indexOf(layer);
    if (index === -1 || layer.closed) return false;
    while (layers.length > index) {
      var closing = layers.pop();
      closing.closed = true; if (closing === layer) closing.result = result;
      if (closing.root && closing.root.hidden === false && closing.hideOnClose !== false) closing.root.hidden = true;
      try { if (closing.onClose) closing.onClose(closing.result); } catch (_) { }
    }
    var target = layer.origin;
    if (usable(target)) cfg.focus(target);
    else if (layer.fallback) cfg.focus(typeof layer.fallback === 'function' ? layer.fallback() : layer.fallback);
    return true;
  }

  function clear() { while (layers.length) pop(layers[0]); }

  // Movimento padrão para camadas simples: botões do root pela posição na tela. Camadas com grade própria usam onKey.
  function defaultKey(layer, event) {
    var root = layer.root; if (!root || !root.querySelectorAll) return false;
    var active = cfg.current();
    var buttons = Array.prototype.filter.call(root.querySelectorAll('button:not(:disabled)'), function (e) { return e.hidden !== true; });
    if (event.keyCode === 13) { if (active && active.click && !event.repeat && buttons.indexOf(active) !== -1) active.click(); return true; }
    if ([37, 38, 39, 40].indexOf(event.keyCode) === -1) return false;
    if (!active || buttons.indexOf(active) === -1) { if (buttons[0]) cfg.focus(buttons[0]); return true; }
    var horizontal = event.keyCode === 37 || event.keyCode === 39, sign = event.keyCode === 37 || event.keyCode === 38 ? -1 : 1;
    var from = active.getBoundingClientRect(), ox = (from.left + from.right) / 2, oy = (from.top + from.bottom) / 2;
    var best = null, bestScore = Infinity;
    buttons.forEach(function (e) {
      if (e === active) return;
      var r = e.getBoundingClientRect(), dx = (r.left + r.right) / 2 - ox, dy = (r.top + r.bottom) / 2 - oy;
      var main = horizontal ? dx : dy, cross = horizontal ? dy : dx;
      var score = main * sign > 8 ? Math.abs(main) + Math.abs(cross) * 2 : Infinity;
      if (score < bestScore) { bestScore = score; best = e; }
    });
    if (best) cfg.focus(best);
    return true; // nas bordas o foco para
  }

  // Devolve true quando a camada do topo tratou (ou engoliu) o botão. false: nenhuma camada, ou ela deixou passar.
  function handleKey(event) {
    var layer = top(); if (!layer) return false;
    if (cfg.yields(event, layer)) return false;
    var handled = false;
    if (layer.onKey) handled = layer.onKey(event) === true;
    else handled = defaultKey(layer, event);
    if (handled) { if (event.preventDefault) event.preventDefault(); return true; }
    if (event.preventDefault) event.preventDefault();
    if (isBack(event)) {
      if (event.repeat) return true; // voltar nunca repete
      if (!layer.onBack || layer.onBack(event) !== false) pop(layer, undefined);
    }
    return true; // foco exclusivo: o resto do botão não vaza para as telas de baixo
  }

  return { push: push, pop: pop, top: top, depth: depth, clear: clear, handleKey: handleKey, configure: configure, scrollInto: scrollInto,
    isBack: isBack, config: cfg, get layers() { return layers.slice(); } };
}());
if (typeof window !== 'undefined') window.SPUi = SPUi;
