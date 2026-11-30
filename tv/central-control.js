/* Seção Controle da Central do app (C3 a C8 do plano do controle): tipo de controle, trocar confirmar/voltar, atalhos, mouse, cliques
   e recursos por Bluetooth. Só no launcher do PC, carregada sob demanda depois de central-settings.js.
   O tipo de controle e a troca de confirmar/voltar podem cortar o próprio controle de quem está mudando: o PC aplica por 15 s e,
   sem confirmação, desfaz sozinho (rotas /api/pc-settings/trial*). A contagem na tela é só aviso; quem desfaz é o PC. */
(function () {
  'use strict';
  var C = SPCentral, Ui = SPUi, S = C.set, make = C.make;
  var TYPES = [
    { id: 'auto', label: 'Automático', hint: 'Detecta o controle conectado' },
    { id: 'dualsense', label: 'DualSense', hint: 'PlayStation' },
    { id: 'xinput', label: 'Xbox / 8BitDo / compatível', hint: '' },
    { id: 'switch-pro', label: 'Switch Pro', hint: 'Suporte experimental' }];
  // Valores de PadButtons que o PC aceita em atalhos e cliques.
  var PAD = [16, 32, 1024, 2048, 256, 512, 64, 128, 1, 2, 4, 8, 4096, 8192];
  var NAMES = {
    dualsense: { 64: 'Create', 128: 'Options', 256: 'L3', 512: 'R3', 16: 'L1', 32: 'R1', 1024: 'L2', 2048: 'R2', 1: '✕', 2: '○', 4: '□', 8: '△', 4096: 'Microfone', 8192: 'Touchpad' },
    'switch-pro': { 64: '−', 128: '+', 256: 'L3', 512: 'R3', 16: 'L', 32: 'R', 1024: 'ZL', 2048: 'ZR', 1: 'B', 2: 'A', 4: 'Y', 8: 'X' },
    xinput: { 64: 'View / Select', 128: 'Menu / Start', 256: 'L3', 512: 'R3', 16: 'LB', 32: 'RB', 1024: 'LT', 2048: 'RT', 1: 'A', 2: 'B', 4: 'X', 8: 'Y', 4096: 'Microfone', 8192: 'Touchpad' }
  };
  function kind() { var data = S.pc; return data && data.controller && data.controller.kind || (data && data.preferences.controllerSource !== 'auto' ? data.preferences.controllerSource : null); }
  function names(value) {
    var table = NAMES[kind()] || NAMES.xinput;
    return PAD.filter(function (v) { return (v & value) !== 0; }).map(function (v) { return table[v] || String(v); }).join(' + ') || 'Nenhum botão';
  }
  function effective() { return S.pc.controllerOptions || S.pc.preferences.controller || {}; }
  function bindingOf(which) { var e = effective(); return e[which] || e[which + 'Binding'] || { buttons: 0, gesture: 'hold', holdMs: 1000 }; }
  function seconds(ms) { return (ms / 1000).toLocaleString('pt-BR') + ' s'; }
  function bindingText(b) { return names(b.buttons) + ' · ' + (b.gesture === 'double-tap' ? 'toque duplo' : 'segurar ' + seconds(b.holdMs)); }
  // O objeto de controle que o PC espera: o que já está salvo para os atalhos (nulo = continua no padrão do controle) e o efetivo para o resto.
  function controllerWith(change) {
    var e = effective(), saved = S.pc.preferences.controller || {};
    return Object.assign({ launcher: saved.launcher || null, mouse: saved.mouse || null, sensitivity: e.sensitivity, deadzone: e.deadzone, curve: e.curve,
      leftClick: e.leftClick, rightClick: e.rightClick, swapConfirmBack: !!e.swapConfirmBack, legacyMicrophone: e.legacyMicrophone !== false }, change);
  }
  function typeName(id) { var t = TYPES.filter(function (x) { return x.id === id; })[0]; return t ? t.label : id; }

  // ---- Teste com volta automática (C3 e C5) ----------------------------------------------------------------------------
  // Devolve true se a mudança ficou, false se voltou ao que era. Quem desfaz é o PC: fechar a tela, sem resposta, falha na página
  // ou fechar o app no meio do teste terminam do mesmo jeito (a configuração anterior).
  function trial(kindName, change, text) {
    var data = S.pc, body = Object.assign({ kind: kindName, revision: data.preferences.revision }, change);
    return C.config.api('/api/pc-settings/trial', body, C.limitFor('/api/pc-settings/trial')).then(function (result) {
      return confirmTrial(kindName, result, text);
    }, function (error) {
      if (error && error.code === 'stale-revision') return S.loadPc().then(function () { var again = Error('Outra tela mudou as configurações antes. A lista foi atualizada: confira e tente de novo.'); again.stale = true; throw again; }, function () { throw error; });
      throw error;
    });
  }
  function confirmTrial(kindName, result, text) {
    var pending = result.trial && result.trial.pending; if (!pending) return Promise.resolve(false);
    var id = pending.id, deadline = Date.now() + pending.secondsLeft * 1000, outcome = 'expired', timer = 0, settled = false;
    var swap = kindName === 'swap';
    var s = C.screen({ id: 'central-trial', title: swap ? 'Testar a troca de botões' : 'Testar o tipo de controle', subtitle: text, small: true,
      onBack: function () { outcome = 'reverted'; return true; }, onClose: function () { clearInterval(timer); } });
    var list = s.useList({ ariaLabel: 'Testar a mudança', pageSize: 2, onPick: function (item) { if (item.id === 'keep') keep(); else { outcome = 'reverted'; s.close(); } } });
    list.setItems([{ id: 'keep', label: swap ? 'Está certo: manter' : 'O controle funciona: manter' }, { id: 'back', label: 'Voltar ao que era' }]);
    s.body.appendChild(make('p', 'ct-note', swap ? 'Confirmar e voltar já valem trocados. Aperte o botão que agora é "confirmar" para manter. Se ficar confuso, aperte "voltar" ou espere.'
      : 'O PC já usa o tipo escolhido. Se este controle ainda funciona, confirme para manter. Sem resposta, o PC volta sozinho ao que era.'));
    s.body.appendChild(list.el);
    s.actions([{ pad: 'confirm', label: 'Escolher', onClick: function () { var item = list.selected(); if (item) { C.sound('confirm'); if (item.id === 'keep') keep(); else { outcome = 'reverted'; s.close(); } } } },
      { pad: 'back', label: 'Voltar ao que era', onClick: function () { s.back(); } }]);
    function tick() {
      var left = Math.max(0, Math.ceil((deadline - Date.now()) / 1000));
      if (left > 0) { s.say('Volta sozinho ao que era em ' + left + (left === 1 ? ' segundo' : ' segundos') + ' se você não confirmar.'); return; }
      if (settled) return;
      clearInterval(timer); outcome = 'expired'; s.say('O tempo acabou. Voltando ao que era…'); s.close();
    }
    function keep() {
      if (settled) return; settled = true; clearInterval(timer);
      s.work(function () {
        return C.config.api('/api/pc-settings/trial/confirm', { id: id }, C.limitFor('/api/pc-settings/trial/confirm')).then(function () { outcome = 'kept'; s.close(); }, function (error) { settled = false; throw error; });
      }, 'Confirmando…').then(function () { if (!s.closed) { outcome = 'expired'; s.say('Não deu para confirmar: a configuração anterior foi restaurada.', true); settled = true; } });
    }
    timer = setInterval(tick, 250); tick(); list.focus();
    return s.done.then(function () {
      if (outcome === 'kept') return S.loadPc().then(function () { return true; });
      // Qualquer outra saída desfaz no PC (a chamada é idempotente: se o PC já voltou, só devolve o estado).
      // Se o PC não conseguiu voltar, a tela não pode dizer que voltou: o erro sobe e aparece na linha de aviso.
      return C.config.api('/api/pc-settings/trial/revert', { id: id }, C.limitFor('/api/pc-settings/trial/revert')).then(function () { return null; }, function (error) { return error || Error('Não foi possível voltar a configuração.'); })
        .then(function (failure) { return S.loadPc().then(function () { if (failure) throw failure; return false; }); });
    });
  }

  // ---- Atalhos (C4) -------------------------------------------------------------------------------------------------------
  function shortcut(which, title, origin) {
    var current = bindingOf(which), draft = { buttons: current.buttons, gesture: current.gesture, holdMs: current.holdMs }, capturing = false, captureTimer = 0, s;
    function dirty() { return draft.buttons !== current.buttons || draft.gesture !== current.gesture || (draft.gesture === 'hold' && draft.holdMs !== current.holdMs); }
    function rows() {
      var out = [{ id: 'button', label: capturing ? 'Aperte no controle o botão que você quer usar…' : 'Mudar o botão', hint: capturing ? 'Cancelar' : names(draft.buttons), onPick: capture },
        { id: 'gesture', label: 'Gesto', hint: draft.gesture === 'double-tap' ? 'Toque duplo' : 'Segurar', disabled: capturing, onPick: askGesture,
          onAdjust: function () { draft.gesture = draft.gesture === 'hold' ? 'double-tap' : 'hold'; s.repaint(); } }];
      if (draft.gesture === 'hold') out.push({ id: 'hold', label: 'Tempo segurando', hint: seconds(draft.holdMs), disabled: capturing,
        onPick: function () { draft.holdMs = draft.holdMs >= 3000 ? 500 : draft.holdMs + 250; s.repaint(); },
        onAdjust: function (d) { draft.holdMs = Math.max(500, Math.min(3000, draft.holdMs + d * 250)); s.repaint(); } });
      out.push({ id: 'save', label: 'Salvar o atalho', hint: dirty() ? 'Há mudanças' : 'Nada mudou', disabled: capturing || !dirty(), onPick: save });
      return out;
    }
    function endCapture() { clearTimeout(captureTimer); capturing = false; s.repaint(); }
    function capture() {
      if (capturing) { C.config.api('/api/hub/controller-capture/cancel', {}, C.limitFor('/api/hub/controller-capture')).catch(function () { }); endCapture(); s.say('Escolha cancelada.'); return; }
      s.work(function () { return C.config.api('/api/hub/controller-capture', {}, C.limitFor('/api/hub/controller-capture')); }, 'Preparando…').then(function (state) {
        if (!state || s.closed) return;
        capturing = true; s.repaint(); poll();
      });
    }
    function poll() {
      C.config.api('/api/hub/controller-capture', undefined, C.limitFor('/api/hub/controller-capture')).then(function (state) {
        if (!capturing || s.closed) return;
        if (state.phase === 'done') {
          draft = { buttons: state.binding.buttons, gesture: state.singlePress ? draft.gesture : state.binding.gesture, holdMs: state.singlePress ? draft.holdMs : state.binding.holdMs };
          endCapture(); s.say('Pronto! ' + names(draft.buttons) + ' escolhido. Salve o atalho para valer.'); s.rowList.select('save', true); return;
        }
        if (state.phase === 'timeout' || state.phase === 'idle') { endCapture(); s.say('Não percebemos nenhum botão. Tente de novo quando quiser.'); return; }
        s.say(state.phase === 'release' ? 'Solte os botões do controle…' : 'Aperte no controle o botão que você quer usar.');
        captureTimer = setTimeout(poll, 120);
      }, function (error) { endCapture(); s.say(error && error.message ? error.message : 'Não foi possível ler o controle.', true); });
    }
    function askGesture() {
      C.choose({ title: 'Gesto do atalho', origin: Ui.config.current(), selected: draft.gesture, options: [{ id: 'hold', label: 'Segurar o botão', checked: draft.gesture === 'hold' }, { id: 'double-tap', label: 'Apertar duas vezes', checked: draft.gesture === 'double-tap' }] }).then(function (id) {
        if (id && !s.closed) { draft.gesture = id; s.repaint(); }
        s.rowList.focus();
      });
    }
    function save() {
      var change = {}; change[which] = { buttons: draft.buttons, gesture: draft.gesture, holdMs: draft.holdMs };
      s.work(function () {
        return S.savePc({ controller: controllerWith(change) }).then(function () { current = bindingOf(which); draft = { buttons: current.buttons, gesture: current.gesture, holdMs: current.holdMs }; s.repaint(); s.say('Atalho salvo.'); });
      }, 'Salvando…');
    }
    s = S.form({ id: 'central-shortcut', title: title, subtitle: 'Escolha o botão e como apertar. O PC recusa dois atalhos iguais.', origin: origin, rows: rows,
      onBack: function () {
        if (capturing) { capture(); return false; }
        if (!dirty()) return true;
        Ui.confirm({ title: 'Descartar a mudança?', message: 'O atalho ainda não foi salvo e continua como estava.', confirmLabel: 'Descartar', cancelLabel: 'Continuar editando', danger: true }).then(function (ok) { if (ok) { draft = { buttons: current.buttons, gesture: current.gesture, holdMs: current.holdMs }; s.close(); } });
        return false;
      }, onClose: function () { clearTimeout(captureTimer); if (capturing) C.config.api('/api/hub/controller-capture/cancel', {}, C.limitFor('/api/hub/controller-capture')).catch(function () { }); } });
    return s.done;
  }
  function shortcutsScreen(origin) {
    var s = S.form({ id: 'central-shortcuts', title: 'Atalhos do controle', subtitle: 'Abrir o launcher e ligar o mouse pelo controle.', origin: origin, rows: function () {
      return [{ id: 'launcher', label: 'Abrir o launcher', hint: bindingText(bindingOf('launcher')), onPick: function () { shortcut('launcher', 'Atalho para abrir o launcher', Ui.config.current()).then(function () { s.repaint(); s.rowList.select('launcher', true); }); } },
        { id: 'mouse', label: 'Ligar o mouse pelo controle', hint: bindingText(bindingOf('mouse')), onPick: function () { shortcut('mouse', 'Atalho do mouse pelo controle', Ui.config.current()).then(function () { s.repaint(); s.rowList.select('mouse', true); }); } }];
    } });
    return s.done;
  }

  // ---- Mouse pelo controle (C7) --------------------------------------------------------------------------------------------
  function pointerScreen(origin) {
    var e = effective(), draft = { sensitivity: e.sensitivity, deadzone: Math.round(e.deadzone * 100), curve: e.curve }, s;
    function dirty() { var now = effective(); return draft.sensitivity !== now.sensitivity || draft.deadzone !== Math.round(now.deadzone * 100) || draft.curve !== now.curve; }
    function bump(field, step, low, high) { return function (d) { var next = Math.round((draft[field] + d * step) * 100) / 100; draft[field] = Math.max(low, Math.min(high, next)); s.repaint(); }; }
    function row(id, label, field, step, low, high, format) {
      var adjust = bump(field, step, low, high);
      return { id: id, label: label, hint: '◀ ' + format(draft[field]) + ' ▶', onAdjust: adjust, onPick: function () { draft[field] = draft[field] + step > high ? low : Math.round((draft[field] + step) * 100) / 100; s.repaint(); } };
    }
    s = S.form({ id: 'central-pointer', title: 'Mouse pelo controle', subtitle: 'Segure ◀ ▶ para ajustar mais rápido. O que você muda só vale ao salvar.', origin: origin, rows: function () {
      return [row('speed', 'Velocidade', 'sensitivity', 100, 100, 4000, String), row('deadzone', 'Zona morta', 'deadzone', 1, 5, 40, function (v) { return v + '%'; }),
        row('curve', 'Curva', 'curve', .1, 1, 3, function (v) { return v.toLocaleString('pt-BR', { minimumFractionDigits: 1, maximumFractionDigits: 1 }); }),
        { id: 'save', label: 'Salvar', hint: dirty() ? 'Há mudanças' : 'Nada mudou', disabled: !dirty(), onPick: save }];
    }, onBack: function () {
      if (!dirty()) return true;
      Ui.confirm({ title: 'Descartar a mudança?', message: 'O que você ajustou ainda não foi salvo.', confirmLabel: 'Descartar', cancelLabel: 'Continuar editando', danger: true }).then(function (ok) { if (ok) { draft = { sensitivity: effective().sensitivity, deadzone: Math.round(effective().deadzone * 100), curve: effective().curve }; s.close(); } });
      return false;
    } });
    function save() {
      s.work(function () {
        return S.savePc({ controller: controllerWith({ sensitivity: draft.sensitivity, deadzone: draft.deadzone / 100, curve: draft.curve }) }).then(function () { s.repaint(); s.say('Mouse atualizado.'); });
      }, 'Salvando…');
    }
    return s.done;
  }

  // ---- Cliques (C8) ---------------------------------------------------------------------------------------------------------
  function clicksScreen(origin) {
    var s = S.form({ id: 'central-clicks', title: 'Cliques do mouse pelo controle', subtitle: 'Qual botão faz cada clique.', origin: origin, rows: function () {
      var e = effective();
      return [{ id: 'leftClick', label: 'Clique esquerdo', hint: names(e.leftClick), onPick: function () { pick('leftClick', 'Clique esquerdo'); } },
        { id: 'rightClick', label: 'Clique direito', hint: names(e.rightClick), onPick: function () { pick('rightClick', 'Clique direito'); } }];
    } });
    function pick(field, title) {
      var e = effective();
      C.choose({ title: title, origin: Ui.config.current(), selected: e[field], options: PAD.map(function (v) { return { id: v, label: names(v), checked: v === e[field] }; }) }).then(function (value) {
        if (!value || value === e[field] || s.closed) { s.rowList.focus(); return; }
        var change = {}; change[field] = value;
        s.work(function () { return S.savePc({ controller: controllerWith(change) }).then(function () { s.repaint(); s.rowList.select(field, true); s.say('Clique atualizado.'); }); }, 'Salvando…');
      });
    }
    return s.done;
  }

  // ---- Tela Controle ------------------------------------------------------------------------------------------------------------
  function controlScreen(origin) {
    var loading = C.screen({ id: 'central-loading', title: 'Controle', subtitle: 'Lendo o controle conectado…', small: true, origin: origin });
    loading.actions([{ pad: 'back', label: 'Voltar', onClick: function () { loading.back(); } }]);
    return loading.work(function () { return S.loadPc(); }).then(function (data) {
      if (!data || loading.closed) return null;
      loading.close('loaded');
      var s, stop;
      function rows() {
        var d = S.pc, p = d.preferences, e = effective(), dual = kind() === 'dualsense' || p.controllerSource === 'dualsense';
        var out = [
          { id: 'type', label: 'Tipo de controle', hint: typeName(p.controllerSource) + (p.controllerSource === 'auto' && d.controller ? ' · ' + d.controller.name : ''), onPick: askType },
          { id: 'swap', label: 'Trocar confirmar e voltar', hint: S.onOff(!!e.swapConfirmBack), onPick: function () { askSwap(!e.swapConfirmBack); }, onAdjust: function (dir) { if ((dir > 0) !== !!e.swapConfirmBack) askSwap(dir > 0); } },
          { id: 'shortcuts', label: 'Atalhos do controle', hint: 'Launcher e mouse', onPick: function () { shortcutsScreen(Ui.config.current()).then(function () { s.repaint(); s.rowList.select('shortcuts', true); }); } },
          { id: 'pointer', label: 'Mouse pelo controle', hint: 'Velocidade, zona morta e curva', onPick: function () { pointerScreen(Ui.config.current()).then(function () { s.repaint(); s.rowList.select('pointer', true); }); } },
          { id: 'clicks', label: 'Cliques do mouse', hint: names(e.leftClick) + ' · ' + names(e.rightClick), onPick: function () { clicksScreen(Ui.config.current()).then(function () { s.repaint(); s.rowList.select('clicks', true); }); } }];
        if (dual) {
          out.push({ id: 'bluetooth', label: 'Recursos por Bluetooth (DualSense)', hint: S.onOff(p.dualSenseBluetoothFeatures !== false), onPick: function () { save({ dualSenseBluetoothFeatures: p.dualSenseBluetoothFeatures === false }, 'Recursos por Bluetooth atualizados.'); }, onAdjust: function (dir) { save({ dualSenseBluetoothFeatures: dir > 0 }, 'Recursos por Bluetooth atualizados.'); } });
          out.push({ id: 'mic', label: 'Atalhos extras do microfone', hint: S.onOff(e.legacyMicrophone !== false), onPick: function () { saveMic(e.legacyMicrophone === false); }, onAdjust: function (dir) { saveMic(dir > 0); } });
        }
        return out;
      }
      function save(change, text) { s.work(function () { return S.savePc(change).then(function () { s.repaint(); s.say(text); }); }, 'Salvando…'); }
      function saveMic(on) { s.work(function () { return S.savePc({ controller: controllerWith({ legacyMicrophone: on }) }).then(function () { s.repaint(); s.say('Atalhos do microfone atualizados.'); }); }, 'Salvando…'); }
      function runTrial(kindName, change, text, done) {
        s.work(function () {
          return trial(kindName, change, text).then(function (kept) { s.repaint(); s.say(kept ? done : 'Voltou ao que era. Nada foi alterado.'); });
        }, 'Aplicando para testar…');
      }
      function askType() {
        var p = S.pc.preferences;
        C.choose({ title: 'Tipo de controle', subtitle: 'O PC aplica por 15 segundos para você testar.', origin: Ui.config.current(), selected: p.controllerSource,
          options: TYPES.map(function (t) { return { id: t.id, label: t.label, hint: t.hint, checked: t.id === p.controllerSource }; }) }).then(function (id) {
          if (!id || id === p.controllerSource || s.closed) { s.rowList.focus(); return; }
          // Trocar o tipo devolve a troca de confirmar/voltar ao padrão do novo tipo (a mesma regra da Central no navegador).
          runTrial('controller', { controllerSource: id, confirmBackOverride: null }, 'Tipo escolhido: ' + typeName(id) + '.', 'Tipo de controle atualizado.');
        });
      }
      function askSwap(on) {
        Ui.confirm({ title: on ? 'Trocar confirmar e voltar?' : 'Desfazer a troca?', message: 'O PC aplica a mudança por 15 segundos para você testar com o controle. Se não confirmar, ele volta sozinho ao que era.', confirmLabel: 'Testar', cancelLabel: 'Cancelar', defaultConfirm: true }).then(function (ok) {
          if (!ok || s.closed) { s.rowList.focus(); return; }
          runTrial('swap', { confirmBackOverride: on }, on ? 'Confirmar e voltar trocados.' : 'Confirmar e voltar no padrão.', 'Botões atualizados.');
        });
      }
      s = S.form({ id: 'central-control', title: 'Controle', subtitle: S.pc.controller ? [S.pc.controller.name, S.pc.controller.note].filter(Boolean).join(' · ') : '', origin: origin, small: false, rows: rows });
      stop = S.onPc(function () { if (!s.closed) { s.sub.textContent = S.pc.controller ? S.pc.controller.name : ''; s.repaint(); } });
      return s.done.then(function () { stop(); });
    });
  }
  S.addSection({ id: 'control', label: 'Controle', hint: function () { var d = S.pc; return d ? typeName(d.preferences.controllerSource) : ''; }, open: controlScreen });
  C.trial = trial; C.controlNames = names;
}());
