/* Aba Configurações da Central do app (fase 4 do plano do controle): pastas e busca, tela e som, e a base das telas de configuração
   (estado do PC, gravação com revisão, tela em lista). Controle fica em central-control.js; TV, Streemu e sistema em central-system.js.
   Só no launcher do PC, carregada sob demanda depois de central.js. Usa as mesmas rotas da Central web (/api/hub/*).
   Gravar nunca repete sozinho: se o tempo acabar, o estado é consultado antes de qualquer nova tentativa. */
(function () {
  'use strict';
  var C = SPCentral, Ui = SPUi, make = C.make;
  var pc = { data: null, listeners: [] };

  // ---- Estado do PC (/api/hub/pc-settings) -------------------------------------------------------------------------------
  function loadPc() {
    return C.config.api('/api/hub/pc-settings', undefined, C.limitFor('/api/hub/pc-settings')).then(function (data) {
      pc.data = data; pc.listeners.slice().forEach(function (l) { try { l(data); } catch (_) { } }); return data;
    });
  }
  function onPc(listener) { pc.listeners.push(listener); return function () { var i = pc.listeners.indexOf(listener); if (i !== -1) pc.listeners.splice(i, 1); }; }
  // Todo campo de `part` aparece igual em `whole` (objetos comparados campo a campo, o que o servidor devolveu a mais não conta).
  function subset(part, whole) {
    if (part === null || typeof part !== 'object') return part === whole || (part === undefined && whole === null);
    if (!whole || typeof whole !== 'object') return false;
    return Object.keys(part).every(function (key) { return subset(part[key], whole[key]); });
  }
  // Grava campos de /api/hub/pc-settings. O corpo leva a revisão que a tela leu: se outra tela salvou antes, o PC recusa (409),
  // a tela relê o estado e nada é apagado em silêncio. Tempo esgotado: consulta o estado antes de dizer qualquer coisa.
  function savePc(change) {
    if (!pc.data) return Promise.reject(Error('As configurações do PC ainda não carregaram.'));
    var body = Object.assign({}, pc.data.preferences, change);
    return C.config.api('/api/hub/pc-settings', body, C.limitFor('/api/hub/pc-settings')).then(loadPc, function (error) {
      if (error && error.code === 'stale-revision') {
        return loadPc().then(function () { var again = Error('Outra tela mudou as configurações antes. A lista foi atualizada: confira e tente de novo.'); again.stale = true; throw again; }, function () { throw error; });
      }
      if (error && error.retryable) {
        return loadPc().then(function (state) {
          if (subset(change, state.preferences)) return state;
          var unsure = Error('O PC demorou a responder e não deu para confirmar a alteração. Confira antes de tentar de novo.'); unsure.unconfirmed = true; throw unsure;
        }, function () { throw error; });
      }
      throw error;
    });
  }
  // Preferências da biblioteca (pastas, Steam, busca automática) pela rota que a Central já usa; a revisão segue junto.
  function saveLibrary(change, landed) {
    var state = C.snapshot(); if (!state) return Promise.reject(Error('A biblioteca ainda não carregou.'));
    return C.write('/api/hub/settings', Object.assign({}, state.preferences, change), landed).then(C.settle, function (error) {
      if (error && error.code === 'stale-revision') return C.load().then(function () { throw error; }, function () { throw error; });
      throw error;
    });
  }

  // ---- Telas ------------------------------------------------------------------------------------------------------------------
  // Tela em lista: cada linha tem rótulo, valor e o que fazer ao escolher; linhas de ajuste também respondem a ◀ ▶.
  // options: { id, title, subtitle, origin, rows(): [{ id, label, hint, disabled, checked, onPick, onAdjust(direction) }], onBack, onClose, extra: [ações do rodapé] }
  function form(options) {
    var byId = {}, adjustable = false, list;
    var s = C.screen({ id: options.id, title: options.title, subtitle: options.subtitle || '', small: options.small !== false, className: options.className, origin: options.origin,
      handleKey: function (event) {
        var k = event.keyCode;
        if (k === 37 || k === 39) {
          var item = list.selected(), row = item && byId[item.id];
          if (row && row.onAdjust && !item.disabled) { if (!s.busy) row.onAdjust(k === 37 ? -1 : 1); return true; }
          return false;
        }
        return options.handleKey ? options.handleKey(event) === true : false;
      },
      onBack: options.onBack, onClose: options.onClose });
    list = s.useList({ ariaLabel: options.title, pageSize: 5, onPick: function (item) { var row = byId[item.id]; if (row && row.onPick && !item.disabled && !s.busy) row.onPick(); } });
    // Uma tela por baixo de outra pode ser repintada (o estado mudou): nesse caso o foco não sai da tela do topo.
    s.isTop = function () { var top = Ui.top(); return !!top && top.root === s.root; };
    function repaint() {
      var rows = options.rows(); byId = {}; adjustable = false;
      rows.forEach(function (row) { byId[row.id] = row; if (row.onAdjust) adjustable = true; });
      var focused = list.focused; if (!s.isTop()) list.focused = false;
      list.setItems(rows.map(function (row) { return { id: row.id, label: row.label, hint: row.hint, disabled: !!row.disabled, checked: !!row.checked }; }));
      list.focused = focused;
      s.actions([{ pad: 'confirm', label: 'Escolher', onClick: function () { var item = list.selected(); if (item && byId[item.id] && byId[item.id].onPick && !item.disabled && !s.busy) { C.sound('confirm'); byId[item.id].onPick(); } } }]
        .concat(adjustable ? [{ pad: 'dpad', label: 'Ajustar', onClick: function () { } }] : [], options.extra || [], [{ pad: 'back', label: options.backLabel || 'Voltar', onClick: function () { s.back(); } }]));
    }
    s.repaint = repaint; s.rowList = list;
    s.body.appendChild(list.el); repaint(); list.focus();
    return s;
  }
  // Texto para ler (estado, resumo): rola com ↑ ↓ e L1/R1; voltar fecha.
  function textScreen(options) {
    var s = C.screen({ id: options.id || 'central-text', title: options.title, subtitle: options.subtitle || '', small: true, origin: options.origin,
      handleKey: function (event) {
        var k = event.keyCode, step = k === 38 ? -60 : k === 40 ? 60 : k === 1003 ? -240 : k === 1004 ? 240 : 0;
        if (!step) return false;
        s.body.scrollTop = Math.max(0, (s.body.scrollTop || 0) + step); return true;
      } });
    var box = make('div', 'ct-text'); box.setAttribute('data-scroll', ''); box.tabIndex = -1;
    s.paint = function (lines) { box.textContent = ''; lines.forEach(function (line) { box.appendChild(make('p', line.big ? 'ct-big' : '', line.text !== undefined ? line.text : line)); }); };
    s.paint(options.lines || []); s.body.appendChild(box);
    s.actions([{ pad: 'dpad', label: 'Rolar', onClick: function () { } }, { pad: 'back', label: 'Voltar', onClick: function () { s.back(); } }]);
    return s;
  }
  function onOff(value) { return value ? 'Ligado' : 'Desligado'; }
  function say(s) { return function (text, error) { s.say(text, error); }; }

  // ---- Seções -------------------------------------------------------------------------------------------------------------------
  // Ordem da lista: o que se mexe mais vem primeiro. Cada arquivo registra a sua seção; a ordem é decidida aqui, não pela ordem de carga.
  var ORDER = ['display', 'control', 'folders', 'tv', 'system'], sections = [];
  function rank(id) { var at = ORDER.indexOf(id); return at === -1 ? ORDER.length : at; }
  function addSection(section) {
    if (sections.some(function (x) { return x.id === section.id; })) return;
    sections.push(section); sections.sort(function (a, b) { return rank(a.id) - rank(b.id); });
  }

  // ---- Pastas e busca (P1 a P6) ---------------------------------------------------------------------------------------
  // 0 = desligada; os demais são os minutos entre uma busca e outra.
  var AUTO = [0, 1, 5, 15, 30];
  function autoValue(p) { return p.automatic === false ? 0 : (p.intervalMinutes || 5); }
  function autoText(m) { return m === 0 ? 'Desligada' : m === 1 ? 'A cada 1 min' : 'A cada ' + m + ' min'; }
  function foldersScreen(origin) {
    var s = form({ id: 'central-folders', title: 'Pastas e busca', subtitle: 'Onde procurar jogos e quando atualizar a biblioteca.', origin: origin, small: false, rows: rows });
    function steamCount() { return (C.snapshot().games || []).filter(function (g) { return g.enabled && g.origin === 'Steam'; }).length; }
    function rows() {
      var state = C.snapshot() || { folders: [], preferences: {}, games: [], notes: [] }, p = state.preferences || {}, out = [];
      out.push({ id: 'add', label: 'Adicionar pasta de jogos', hint: '', onPick: add });
      (state.folders || []).forEach(function (f, i) {
        out.push({ id: 'f:' + i, label: f.path, hint: !f.available ? 'Indisponível' : f.enabled ? 'Procurando aqui' : 'Desligada', onPick: function () { folder(f); } });
      });
      if (!(state.folders || []).length) out.push({ id: 'nofolder', label: 'Nenhuma pasta adicionada.', hint: '', disabled: true });
      out.push({ id: 'steam', label: 'Buscar na Steam', hint: onOff(p.steam !== false) + (p.steam !== false ? ' · ' + steamCount() + (steamCount() === 1 ? ' jogo' : ' jogos') : ''), onPick: function () { toggleLibrary({ steam: p.steam === false }, 'Busca da Steam atualizada.'); }, onAdjust: function (d) { toggleLibrary({ steam: d > 0 }, 'Busca da Steam atualizada.'); } });
      // Uma linha só: desligada ou de quantos em quantos minutos. Grava as duas preferências juntas (automatic + intervalMinutes).
      out.push({ id: 'auto', label: 'Busca automática', hint: autoText(autoValue(p)), onPick: askAuto,
        onAdjust: function (d) { var at = AUTO.indexOf(autoValue(p)); if (at === -1) at = AUTO.indexOf(5); var next = AUTO[Math.max(0, Math.min(AUTO.length - 1, at + d))]; if (next !== autoValue(p)) setAuto(next); } });
      out.push({ id: 'scan', label: 'Buscar jogos agora', hint: state.lastScan ? 'Última busca: ' + C.formatTime(state.lastScan) : 'Ainda não realizada', onPick: scan });
      out.push({ id: 'result', label: 'Resultado das buscas', hint: (state.notes || []).length ? (state.notes || []).length + (state.notes.length === 1 ? ' aviso' : ' avisos') : 'Sem avisos', onPick: results });
      return out;
    }
    var stop = C.subscribe(function () { if (!s.closed) s.repaint(); });
    s.done.then(stop);
    function add() {
      s.work(function () {
        return C.config.pickPath({ kind: 'folder', title: 'Adicionar pasta de jogos', origin: Ui.config.current() }).then(function (path) {
          if (!path || s.closed) { s.rowList.focus(); return; }
          var state = C.snapshot();
          if ((state.preferences.folders || []).some(function (f) { return C.sameFile(f.path, path); })) { s.say('Essa pasta já está na lista.'); return; }
          s.say('Procurando jogos…');
          return saveLibrary({ folders: state.preferences.folders.concat([{ path: path, enabled: true }]) }, function (now) { return (now.preferences.folders || []).some(function (f) { return C.sameFile(f.path, path); }); })
            .then(function (now) { C.afterChange(); s.say('Pasta adicionada. ' + (now.games || []).filter(function (g) { return g.enabled; }).length + ' jogos na biblioteca.'); });
        });
      });
    }
    function folder(f) {
      C.choose({ title: f.path, subtitle: 'O que fazer com esta pasta', origin: Ui.config.current(), options: [
        { id: 'toggle', label: f.enabled ? 'Desligar a busca nesta pasta' : 'Ligar a busca nesta pasta' }, { id: 'remove', label: 'Remover da lista' }] }).then(function (choice) {
        if (!choice || s.closed) { s.rowList.focus(); return; }
        if (choice === 'toggle') {
          s.work(function () {
            return saveLibrary({ folders: C.snapshot().preferences.folders.map(function (x) { return x.path === f.path ? { path: x.path, enabled: !f.enabled } : x; }) },
              function (now) { return (now.preferences.folders || []).some(function (x) { return x.path === f.path && x.enabled === !f.enabled; }); }).then(function () { C.afterChange(); s.say(f.enabled ? 'Pasta desligada.' : 'Pasta ligada.'); });
          }, 'Atualizando…');
        } else {
          Ui.confirm({ title: 'Remover esta pasta da busca?', message: f.path + '\nOs arquivos não são apagados: o ' + C.config.brand + ' só deixa de procurar jogos aqui.', confirmLabel: 'Remover', danger: true }).then(function (ok) {
            if (!ok || s.closed) { s.rowList.focus(); return; }
            s.work(function () {
              return saveLibrary({ folders: C.snapshot().preferences.folders.filter(function (x) { return x.path !== f.path; }) }, function (now) { return !(now.preferences.folders || []).some(function (x) { return x.path === f.path; }); })
                .then(function () { C.afterChange(); s.say('Pasta removida da busca. Os arquivos foram preservados.'); });
            }, 'Removendo…');
          });
        }
      });
    }
    function toggleLibrary(change, text) {
      s.work(function () {
        return saveLibrary(change, function (now) { return Object.keys(change).every(function (k) { return now.preferences[k] === change[k]; }); }).then(function () { C.afterChange(); s.say(text); });
      }, 'Salvando…');
    }
    function setAuto(minutes) {
      toggleLibrary(minutes === 0 ? { automatic: false } : { automatic: true, intervalMinutes: minutes }, 'Busca automática atualizada.');
    }
    function askAuto() {
      var current = autoValue((C.snapshot() || {}).preferences || {});
      C.choose({ title: 'Busca automática', subtitle: 'Com que frequência o ' + C.config.brand + ' procura jogos novos.', origin: Ui.config.current(), selected: current,
        options: AUTO.map(function (m) { return { id: m, label: autoText(m), checked: m === current }; }) }).then(function (minutes) {
        if (minutes !== null && minutes !== undefined && minutes !== current && !s.closed) setAuto(minutes); else s.rowList.focus();
      });
    }
    function scan() {
      s.work(function () {
        return C.write('/api/hub/scan', {}, null).then(C.settle).then(function (state) { C.afterChange(); s.say('Busca concluída. ' + (state.games || []).filter(function (g) { return g.enabled; }).length + ' jogos na biblioteca.'); });
      }, 'Buscando jogos instalados…');
    }
    function results() {
      var state = C.snapshot() || {}, lines = [];
      lines.push({ text: state.lastScan ? 'Última busca: ' + C.formatTime(state.lastScan) + '.' : 'Nenhuma busca realizada ainda.' });
      lines.push({ text: state.preferences && state.preferences.automatic === false ? 'Busca automática pausada.' : 'Próxima busca: ' + (state.nextScan ? C.formatTime(state.nextScan) : 'agendada pelo auxiliar') + '.' });
      var all = C.rows(); lines.push({ text: all.filter(function (g) { return g.enabled; }).length + ' jogos na biblioteca · ' + all.filter(function (g) { return !g.available; }).length + ' precisam de atenção.' });
      (state.notes || []).length ? state.notes.forEach(function (n) { lines.push({ text: n }); }) : lines.push({ text: 'Nenhum aviso na última busca.' });
      var t = textScreen({ id: 'central-scan-results', title: 'Resultado das buscas', lines: lines, origin: Ui.config.current() });
      t.done.then(function () { s.rowList.focus(); });
    }
    return s.done;
  }
  addSection({ id: 'folders', label: 'Pastas e busca', hint: function () { var state = C.snapshot(); return state ? (state.folders || []).length + ((state.folders || []).length === 1 ? ' pasta' : ' pastas') : ''; }, open: foldersScreen });

  // ---- Tela e som (C1, C2, C12) -----------------------------------------------------------------------------------------
  function screenName(p, data) {
    if (!p.displayPath) return 'Automático';
    var at = (data.screens || []).filter(function (x) { return x.available; }).findIndex(function (x) { return x.devicePath === p.displayPath; });
    return at === -1 ? 'Tela salva indisponível' : (at + 1) + ' · ' + data.screens.filter(function (x) { return x.available; })[at].name;
  }
  function audioName(p, data) {
    if (!p.audioDeviceId) return 'Automático';
    if (p.audioDeviceId === 'keep') return 'Manter a saída atual do Windows';
    var found = (data.audio || []).filter(function (d) { return d.id === p.audioDeviceId; })[0];
    return found ? found.name : 'Saída salva indisponível';
  }
  function displayScreen(origin) {
    var s, stop;
    function rows() {
      var data = pc.data, p = data.preferences;
      return [
        { id: 'display', label: 'Tela do jogo', hint: screenName(p, data), onPick: askDisplay },
        { id: 'audio', label: 'Saída de áudio ao iniciar o jogo', hint: audioName(p, data), onPick: askAudio },
        { id: 'restore', label: 'Restaurar a TV ao terminar', hint: onOff(p.restoreTvState), onPick: function () { save({ restoreTvState: !p.restoreTvState }, 'Preferência salva.'); }, onAdjust: function (d) { save({ restoreTvState: d > 0 }, 'Preferência salva.'); } }
      ];
    }
    function save(change, text) { return s.work(function () { return savePc(change).then(function () { s.repaint(); s.say(text); }); }, 'Salvando…'); }
    function askDisplay() {
      var data = pc.data, p = data.preferences, options = [{ id: 'auto', label: 'Automático · tela única ou único HDMI', checked: !p.displayPath }];
      (data.screens || []).filter(function (x) { return x.available; }).forEach(function (x, i) { options.push({ id: x.devicePath, label: (i + 1) + ' · ' + x.name, hint: x.width + ' × ' + x.height + ' · ' + Math.round(x.hz) + ' Hz', checked: x.devicePath === p.displayPath }); });
      if (p.displayPath && !(data.screens || []).some(function (x) { return x.available && x.devicePath === p.displayPath; })) options.push({ id: p.displayPath, label: 'Tela salva indisponível', hint: 'Reconecte ou escolha outra', checked: true });
      C.choose({ title: 'Tela do jogo', subtitle: 'Onde o jogo abre quando você inicia uma sessão.', options: options, selected: p.displayPath || 'auto', origin: Ui.config.current() }).then(function (id) {
        if (!id || s.closed) { s.rowList.focus(); return; }
        save({ displayPath: id === 'auto' ? null : id }, 'Tela do jogo atualizada.');
      });
    }
    function askAudio() {
      var data = pc.data, p = data.preferences, options = [{ id: 'auto', label: 'Automático · áudio da tela de jogo', checked: !p.audioDeviceId }, { id: 'keep', label: 'Manter a saída atual do Windows', checked: p.audioDeviceId === 'keep' }];
      (data.audio || []).forEach(function (d) { options.push({ id: d.id, label: d.name, checked: d.id === p.audioDeviceId }); });
      if (p.audioDeviceId && p.audioDeviceId !== 'keep' && !(data.audio || []).some(function (d) { return d.id === p.audioDeviceId; })) options.push({ id: p.audioDeviceId, label: 'Saída salva indisponível', checked: true });
      C.choose({ title: 'Saída de áudio ao iniciar', subtitle: 'Vale só durante a sessão de jogo.', options: options, selected: p.audioDeviceId || 'auto', origin: Ui.config.current() }).then(function (id) {
        if (!id || s.closed) { s.rowList.focus(); return; }
        save({ audioDeviceId: id === 'auto' ? null : id }, 'Saída de áudio atualizada.');
      });
    }
    var loading = C.screen({ id: 'central-loading', title: 'Tela e som', subtitle: 'Lendo as telas e saídas de áudio do PC…', small: true, origin: origin });
    loading.actions([{ pad: 'back', label: 'Voltar', onClick: function () { loading.back(); } }]);
    return loading.work(function () { return loadPc(); }).then(function (data) {
      if (loading.closed) return null;
      if (!data) return null;
      loading.close('loaded');
      s = form({ id: 'central-display', title: 'Tela e som', subtitle: 'Monitores do PC e a saída de áudio do Windows ficam em Configurações do launcher.', origin: origin, rows: rows });
      stop = onPc(function () { if (!s.closed) s.repaint(); });
      return s.done.then(function () { stop(); });
    });
  }
  addSection({ id: 'display', label: 'Tela e som', hint: function () { return pc.data ? screenName(pc.data.preferences, pc.data) : ''; }, open: displayScreen });

  // ---- Aba -------------------------------------------------------------------------------------------------------------------------
  C.register({ id: 'settings', label: 'Configurações', title: 'Configurações do PC', create: function (ctx) {
    var shell = ctx.screen, el = make('div', 'ct-settings');
    var list = Ui.list({ ariaLabel: 'Configurações do PC', pageSize: 6, onMove: function () { C.sound('move'); }, onPick: function (item) { C.sound('confirm'); open(item.id); } });
    el.appendChild(list.el);
    // Repintar com outra tela por cima não pode puxar o foco para cá.
    function paint() {
      var focused = list.focused; if (Ui.depth() > 1) list.focused = false;
      list.setItems(sections.map(function (x) { return { id: x.id, label: x.label, hint: x.hint ? x.hint() : '' }; }));
      list.focused = focused;
    }
    function open(id) {
      var section = sections.filter(function (x) { return x.id === id; })[0]; if (!section) return;
      var origin = Ui.config.current();
      Promise.resolve().then(function () { return section.open(origin); }).then(function () { paint(); list.select(id, true); }, function (error) {
        shell.say(error && error.message ? error.message : 'Não foi possível abrir esta tela. Tente de novo.', true); list.select(id, true);
      });
    }
    // Lê o PC uma vez ao entrar na aba para que os resumos (tela, controle, versão) já apareçam.
    function warm() { loadPc().then(paint, function () { }); }
    return { el: el, focus: function () { paint(); list.focus(); }, onShow: function () { paint(); warm(); }, refresh: paint, handleKey: function (event) { return list.handleKey(event); },
      footer: function () { return [{ pad: 'confirm', label: 'Abrir', onClick: function () { var item = list.selected(); if (item) { C.sound('confirm'); open(item.id); } } }]; },
      dirty: function () { return false; } };
  } });

  C.set = { loadPc: loadPc, savePc: savePc, saveLibrary: saveLibrary, onPc: onPc, form: form, textScreen: textScreen, addSection: addSection, onOff: onOff, say: say, subset: subset,
    get pc() { return pc.data; }, get sections() { return sections.slice(); } };
}());
