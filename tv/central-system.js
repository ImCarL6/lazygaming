/* Seções TV e Streemu e Sistema da Central do app (C9, C10, C11, C13 a C16 e L7 do plano do controle): conexão da TV, Streemu,
   atualizações, pausar ou sair, configuração inicial, estado e diagnóstico. Só no launcher do PC, depois de central-settings.js.
   O que o Windows ou outro programa exige (UAC do Tizen, login Samsung, permissão na janela do Streemu) não é contornado:
   a tela avisa antes que vai precisar de mouse ou teclado e oferece "Fazer depois". */
(function () {
  'use strict';
  var C = SPCentral, Ui = SPUi, S = C.set;
  var POLL = 1500;
  function api(path, payload) { return C.config.api(path, payload, C.limitFor(path)); }
  function action(name) {
    var run = C.config.actions && C.config.actions[name];
    if (!run) return Promise.reject(Error('Esta etapa não está disponível aqui. Use a Central no navegador (recuperação), que exige mouse e teclado.'));
    // A etapa tem tela própria no launcher: a Central fecha antes, para ela receber o controle.
    if (C.shell) C.shell.close();
    return Promise.resolve().then(run);
  }
  function loading(title, subtitle, origin) {
    var l = C.screen({ id: 'central-loading', title: title, subtitle: subtitle, small: true, origin: origin });
    l.actions([{ pad: 'back', label: 'Voltar', onClick: function () { l.back(); } }]); return l;
  }
  // Abre `build(data)` depois de ler `read()`; se a leitura falhar, a tela de espera fica com o motivo.
  function opened(title, subtitle, origin, read, build) {
    var l = loading(title, subtitle, origin);
    return l.work(read).then(function (data) { if (data === undefined || l.closed) return null; l.close('loaded'); return build(data); });
  }

  // ---- Código da TV (C9) -------------------------------------------------------------------------------------------------
  function tvCode(origin) {
    var paired = S.pc.tvSetup.paired;
    return (paired ? Ui.confirm({ title: 'Parear uma nova TV?', message: 'Isso substitui o vínculo atual. Para a mesma TV, use Recuperar conexão no app da TV. Gerar um código novo?', confirmLabel: 'Gerar código', cancelLabel: 'Cancelar', origin: origin }) : Promise.resolve(true)).then(function (ok) {
      if (!ok) return null;
      return opened('Código para a TV', 'Gerando o código…', origin, function () { return api('/api/local-pairing', {}); }, function (result) {
        var code = String(result.code || '').replace(/^(\d{3})(\d{3})$/, '$1 $2');
        var t = S.textScreen({ id: 'central-tv-code', title: 'Código para a TV', origin: origin, lines: [{ text: code, big: true }, 'Válido por ' + Math.round((result.expiresIn || 300) / 60) + ' minutos.',
          'Na TV, abra o ' + C.config.brand + ' e digite este código na tela de conexão.', (result.addresses || []).length ? 'Endereço do PC: ' + result.addresses.join(' · ') : ''].filter(function (l) { return l !== ''; }) });
        return t.done;
      });
    });
  }

  // ---- Streemu (C10) ----------------------------------------------------------------------------------------------------------
  var STREEMU = {
    'nao-instalado': ['Streemu não instalado', 'Instale o Streemu neste PC para transmitir os jogos aos amigos e volte aqui para conectar.'],
    desconectado: ['Não conectado', 'Conecte para transmitir o jogo pelo launcher.'],
    pareando: ['Aguardando a sua permissão no Streemu', 'Confira se o mesmo código aparece no Streemu e escolha Permitir lá.'],
    conectado: ['Conectado', 'Pronto para transmitir pelo launcher.']
  };
  function streemuText(info) {
    var t = STREEMU[info && info.estado]; if (!t) return ['', ''];
    if (info.estado === 'conectado') return [info.aoVivo ? 'Conectado · live no ar' : 'Conectado', info.canal ? t[1] : 'Abra o Streemu para transmitir pelo launcher.'];
    return t;
  }

  // ---- Atualizações (C11) -------------------------------------------------------------------------------------------------
  function updateText(info) {
    var latest = info.latest, status, note = '';
    if (info.state === 'checking') status = 'Procurando atualização…';
    else if (info.state === 'downloading') status = 'Baixando a versão ' + latest + '…';
    else if (info.state === 'installing') { status = 'Instalando a versão ' + latest + '…'; note = 'O ' + C.config.brand + ' fecha e abre de novo sozinho em instantes.'; }
    else if (info.state === 'ready' && info.blockers && info.blockers.length) { status = 'A versão ' + latest + ' está pronta.'; note = 'Instala quando estes pontos terminarem: ' + info.blockers.join('; ') + '.'; }
    else if (info.state === 'ready') status = 'A versão ' + latest + ' está pronta para instalar.';
    else if (info.state === 'failed') { status = latest ? 'Não foi possível atualizar para a versão ' + latest + '.' : 'Não foi possível procurar atualização.'; note = info.reason || ''; }
    else if (latest && info.portable) { status = 'Há uma versão nova: ' + latest + '.'; note = 'Esta é uma cópia portátil. Baixe a versão nova e substitua os arquivos manualmente.'; }
    else if (latest) { status = 'Há uma versão nova: ' + latest + '.'; note = info.enabled ? 'Ela será instalada sozinha quando o PC estiver livre.' : 'A atualização automática está desligada. Use Atualizar agora quando quiser.'; }
    else if (info.upToDate) { status = 'Você está na versão mais recente.'; note = info.reason || ''; }
    else if (!info.lastChecked) { status = 'Ainda não procuramos uma versão nova.'; note = info.reason || 'Use Procurar agora para conferir.'; }
    else { status = 'Não foi possível confirmar se há versão nova.'; note = info.reason || 'Use Procurar agora para tentar de novo.'; }
    return [status, note];
  }
  function updatesScreen(origin) {
    return opened('Atualizações', 'Lendo a versão instalada…', origin, function () { return api('/api/hub/update'); }, function (first) {
      var info = first, timer = 0, acked = false, s;
      function busy() { return !!(info.working || ['checking', 'downloading', 'installing'].indexOf(info.state) !== -1); }
      function adopt(next) { info = next; if (!s.closed) { s.repaint(); notice(); } return next; }
      function notice() {
        var n = info.notice; if (!n || acked) return; acked = true;
        s.say(n.kind === 'updated' ? 'Atualizado para a versão ' + n.version + '.' + (n.reason ? ' ' + n.reason : '') : 'A atualização para a versão ' + (n.version || 'nova') + ' não foi concluída. ' + (n.reason || ''));
        api('/api/hub/update/ack', {}).catch(function () { });
      }
      function rows() {
        var text = updateText(info), out = [{ id: 'status', label: text[0], hint: text[1], disabled: true },
          { id: 'auto', label: 'Atualização automática', hint: S.onOff(!!info.enabled), onPick: function () { toggleAuto(!info.enabled); }, onAdjust: function (d) { toggleAuto(d > 0); } },
          { id: 'check', label: 'Procurar agora', hint: busy() ? 'Aguarde…' : '', disabled: busy(), onPick: function () { call('/api/hub/update/check', 'Procurando atualização…'); } }];
        if (info.canApply) out.push({ id: 'apply', label: 'Atualizar agora', hint: 'Versão ' + info.latest, disabled: busy(), onPick: apply });
        return out;
      }
      function call(path, text, payload) {
        return s.work(function () { return api(path, payload || {}).then(adopt, function (error) { return api('/api/hub/update').then(adopt, function () { }).then(function () { throw error; }); }); }, text);
      }
      function toggleAuto(on) { call('/api/hub/update', on ? 'Ligando a atualização automática…' : 'Desligando a atualização automática…', { autoUpdate: on }).then(function () { if (!s.closed) s.say(on ? 'Atualização automática ligada.' : 'Atualização automática desligada. Nenhuma consulta será feita sozinha.'); }); }
      function apply() {
        Ui.confirm({ title: 'Atualizar agora?', message: 'O ' + C.config.brand + ' baixa e instala a versão ' + info.latest + ' e fecha e abre de novo sozinho. Salve o que estiver fazendo.', confirmLabel: 'Atualizar', cancelLabel: 'Agora não' }).then(function (ok) {
          if (ok && !s.closed) call('/api/hub/update/apply', 'Preparando a atualização…'); else s.rowList.focus();
        });
      }
      s = S.form({ id: 'central-updates', title: 'Atualizações', subtitle: 'Versão instalada: ' + info.version, origin: origin, rows: rows, onClose: function () { clearInterval(timer); } });
      timer = setInterval(function () { if (s.closed) { clearInterval(timer); return; } if (busy() && !s.busy) api('/api/hub/update').then(adopt, function () { }); }, POLL);
      notice();
      return s.done;
    });
  }

  // ---- TV e Streemu ----------------------------------------------------------------------------------------------------------
  function tvScreen(origin) {
    return opened('TV e Streemu', 'Lendo a conexão da TV…', origin, function () {
      return Promise.all([S.loadPc(), api('/api/hub/setup').catch(function () { return {}; }), api('/api/hub/streemu').catch(function () { return null; })]).then(function (r) { return { setup: r[1], streemu: r[2] }; });
    }, function (first) {
      var setup = first.setup, streemu = first.streemu, timer = 0, s, stop;
      function rows() {
        var d = S.pc, p = d.preferences, tv = d.tvSetup, out = [], state = streemu && streemu.disponivel !== false ? streemu.estado : null, text = streemuText(streemu);
        if (setup && setup.samsungHint) out.push({ id: 'hint', label: 'TV Samsung detectada neste PC', hint: 'Configurar ou agora não', onPick: askHint });
        out.push({ id: 'integration', label: 'Acesso da TV pela rede', hint: S.onOff(!!p.tvIntegrationEnabled) + (p.tvIntegrationEnabled !== tv.lanEnabled ? ' · reinicie para aplicar' : ''),
          onPick: function () { saveIntegration(!p.tvIntegrationEnabled); }, onAdjust: function (dir) { saveIntegration(dir > 0); } });
        if (p.tvIntegrationEnabled !== tv.lanEnabled) out.push({ id: 'restart', label: 'Reiniciar o ' + C.config.brand + ' para aplicar', hint: '', onPick: restart });
        out.push({ id: 'code', label: 'Código para conectar a TV', hint: tv.lanEnabled ? (tv.paired ? 'Já existe uma TV pareada' : 'Gerar código') : 'Ligue o acesso pela rede', disabled: !tv.lanEnabled, onPick: function () { tvCode(Ui.config.current()).then(function () { s.rowList.select('code', true); }); } });
        out.push({ id: 'setup', label: 'Configurar a TV Samsung', hint: 'Passo a passo', onPick: setupTv });
        if (state) {
          out.push({ id: 'streemuStatus', label: 'Streemu: ' + text[0], hint: text[1], disabled: true });
          if (state === 'pareando' && streemu.codigo) out.push({ id: 'streemuCode', label: 'Código ' + String(streemu.codigo).replace(/^(\d{3})(\d{3})$/, '$1 $2'), hint: 'O mesmo código aparece no Streemu', disabled: true });
          if (state === 'desconectado') out.push({ id: 'connect', label: 'Conectar ao Streemu', hint: '', onPick: connect });
          if (state === 'pareando') out.push({ id: 'cancel', label: 'Cancelar a conexão', hint: '', onPick: function () { streemuAct('/api/hub/streemu/cancelar', 'Conexão cancelada.'); } });
          if (state === 'conectado') out.push({ id: 'disconnect', label: 'Desconectar do Streemu', hint: '', onPick: disconnect });
        }
        return out;
      }
      function saveIntegration(on) { s.work(function () { return S.savePc({ tvIntegrationEnabled: on }).then(function () { s.repaint(); s.say(on ? 'Acesso da TV ligado. Reinicie o ' + C.config.brand + ' para aplicar.' : 'Acesso da TV desligado. Reinicie o ' + C.config.brand + ' para aplicar.'); }); }, 'Salvando…'); }
      function restart() {
        Ui.confirm({ title: 'Reiniciar o ' + C.config.brand + '?', message: 'O app fecha e abre de novo sozinho em instantes. Não faça isso durante um jogo.', confirmLabel: 'Reiniciar', cancelLabel: 'Agora não' }).then(function (ok) {
          if (ok && !s.closed) s.work(function () { return api('/api/hub/restart', {}).then(function () { s.say('Reiniciando…'); }); }, 'Reiniciando…'); else s.rowList.focus();
        });
      }
      // X1 e X2: a configuração da TV pode pedir a permissão do Windows e o login na conta Samsung, que não passam pelo controle.
      function setupTv() {
        Ui.confirm({ title: 'Configurar a TV Samsung agora?', message: 'Algumas etapas pedem a permissão do Windows e o login na sua conta Samsung. Elas ainda não funcionam só com o controle: vai precisar de mouse ou teclado.', confirmLabel: 'Continuar', cancelLabel: 'Fazer depois' }).then(function (ok) {
          if (!ok || s.closed) { s.rowList.focus(); return; }
          action('tv').catch(function (error) { if (!s.closed) s.say(error.message, true); });
        });
      }
      function askHint() {
        C.choose({ title: 'TV Samsung detectada', subtitle: 'O ' + C.config.brand + ' pode configurar a TV para jogar nela.', origin: Ui.config.current(), options: [{ id: 'configure', label: 'Configurar a TV' }, { id: 'dismiss', label: 'Agora não' }] }).then(function (id) {
          if (!id || s.closed) { s.rowList.focus(); return; }
          if (id === 'configure') { setupTv(); return; }
          s.work(function () { return api('/api/hub/samsung-hint/dismiss', {}).then(function () { setup = Object.assign({}, setup, { samsungHint: false }); s.repaint(); s.say('Certo. Você pode configurar a TV depois, aqui mesmo.'); }); }, 'Salvando…');
        });
      }
      // X5: a permissão para o app se conectar ao Streemu é dada na janela do Streemu, que ainda não usa o controle.
      function connect() {
        Ui.confirm({ title: 'Conectar ao Streemu?', message: 'O Streemu abre e pede a sua permissão numa janela própria, que ainda não usa o controle: vai precisar de mouse ou teclado para escolher Permitir.', confirmLabel: 'Conectar', cancelLabel: 'Fazer depois' }).then(function (ok) {
          if (ok && !s.closed) streemuAct('/api/hub/streemu/conectar', 'Conectando… confira o Streemu.'); else s.rowList.focus();
        });
      }
      function disconnect() {
        Ui.confirm({ title: 'Desconectar do Streemu?', message: 'Neste PC, o ' + C.config.brand + ' deixa de transmitir pelo Streemu. Para conectar de novo, use Conectar ao Streemu e dê a permissão lá.', confirmLabel: 'Desconectar', danger: true }).then(function (ok) {
          if (ok && !s.closed) streemuAct('/api/hub/streemu/desconectar', 'Desconectado do Streemu neste PC.'); else s.rowList.focus();
        });
      }
      function streemuAct(path, text) { s.work(function () { return api(path, {}).then(function (info) { streemu = info; s.repaint(); s.say(text); }); }, 'Aguarde…'); }
      s = S.form({ id: 'central-tv', title: 'TV e Streemu', subtitle: 'Conexão da TV Samsung e do Streemu.', origin: origin, small: false, rows: rows, onClose: function () { clearInterval(timer); } });
      stop = S.onPc(function () { if (!s.closed) s.repaint(); });
      // Enquanto espera a permissão no Streemu, acompanha o pedido.
      timer = setInterval(function () { if (s.closed) { clearInterval(timer); return; } if (streemu && streemu.estado === 'pareando' && !s.busy) api('/api/hub/streemu').then(function (info) { streemu = info; if (!s.closed) s.repaint(); }, function () { }); }, POLL);
      return s.done.then(function () { stop(); });
    });
  }

  // ---- Estado e diagnóstico (C16, L7) ---------------------------------------------------------------------------------------
  function statusScreen(origin) {
    return opened('Estado do sistema', 'Lendo o estado do PC…', origin, function () { return Promise.all([api('/api/status'), S.loadPc()]); }, function (r) {
      var state = r[0], d = r[1], lib = C.snapshot(), games = state.state && state.state.games ? state.state.games.length : (lib && (lib.games || []).length) || 0;
      var lines = [{ text: 'Aplicativo: ' + (state.enabled ? 'ativo neste PC' : 'pausado') }, { text: 'Versão: ' + state.version }, { text: 'Biblioteca: ' + games + (games === 1 ? ' jogo' : ' jogos') },
        { text: 'Controle: ' + (d.controller && d.controller.connected ? d.controller.name + ' conectado' : 'confira a conexão USB ou Bluetooth') },
        { text: 'Busca automática: ' + (lib && lib.preferences && lib.preferences.automatic !== false && state.enabled ? 'ativada' : 'pausada') },
        { text: 'Acesso da TV pela rede: ' + (d.tvSetup.lanEnabled ? 'ativo' : 'desligado') + (d.tvSetup.paired ? ' · TV pareada' : ' · nenhuma TV pareada') }];
      return S.textScreen({ id: 'central-status', title: 'Estado do sistema', origin: origin, lines: lines }).done;
    });
  }
  function diagnosticsScreen(origin) {
    return opened('Diagnóstico', 'Lendo o resumo…', origin, function () { return api('/api/hub/diagnostics'); }, function (info) {
      var s = S.form({ id: 'central-diagnostics', title: 'Diagnóstico', subtitle: info.version ? 'Versão ' + info.version : '', origin: origin, rows: function () {
        return [{ id: 'summary', label: !info.available ? 'Não foi possível gravar relatórios neste PC' : info.issues ? info.issues + (info.issues === 1 ? ' problema registrado' : ' problemas registrados') + ' nesta execução' : 'Nenhum problema registrado nesta execução',
          hint: info.available ? '' : 'Confira o espaço livre e as permissões do seu usuário.', disabled: true },
          { id: 'open', label: 'Abrir a pasta dos relatórios', hint: 'Abre o Explorador de Arquivos do PC', disabled: !info.available, onPick: open }];
      } });
      function open() {
        s.work(function () { return api('/api/hub/diagnostics/open', {}).then(function () { s.say('Relatório preparado. A pasta foi aberta no PC; ela exige mouse ou teclado.'); }); }, 'Preparando o relatório…');
      }
      return s.done;
    });
  }

  // ---- Sistema ---------------------------------------------------------------------------------------------------------------------
  function systemScreen(origin) {
    return opened('Sistema', 'Lendo o estado do app…', origin, function () { return Promise.all([api('/api/hub/activity'), S.loadPc()]); }, function (r) {
      var active = r[0].enabled, s;
      function rows() {
        return [{ id: 'updates', label: 'Atualizações', hint: 'Procurar e instalar versões novas', onPick: function () { updatesScreen(Ui.config.current()).then(function () { s.rowList.select('updates', true); }); } },
          { id: 'status', label: 'Estado do sistema', hint: 'Versão, biblioteca e controle', onPick: function () { statusScreen(Ui.config.current()).then(function () { s.rowList.select('status', true); }); } },
          { id: 'diagnostics', label: 'Diagnóstico', hint: 'Resumo dos problemas registrados', onPick: function () { diagnosticsScreen(Ui.config.current()).then(function () { s.rowList.select('diagnostics', true); }); } },
          { id: 'review', label: 'Refazer a configuração inicial', hint: 'Tela, controle, atalhos e pastas', onPick: review },
          { id: 'web', label: 'Central no navegador (recuperação)', hint: 'Exige mouse e teclado', onPick: openWeb },
          { id: 'activity', label: active ? 'Pausar o ' + C.config.brand : 'Ativar o ' + C.config.brand, hint: active ? 'Ativo' : 'Pausado', onPick: pause },
          { id: 'quit', label: 'Sair do ' + C.config.brand, hint: 'Fecha o app', onPick: quit }];
      }
      function review() {
        Ui.confirm({ title: 'Refazer a configuração inicial?', message: 'O assistente do launcher abre de novo, com as suas escolhas atuais já marcadas. Nada é apagado.', confirmLabel: 'Refazer', cancelLabel: 'Cancelar' }).then(function (ok) {
          if (!ok || s.closed) { s.rowList.focus(); return; }
          action('review').catch(function (error) { if (!s.closed) s.say(error.message, true); });
        });
      }
      // Versão web da Central, para quando a do app não abrir. Não usa o controle, por isso o aviso e o "Fazer depois".
      function openWeb() {
        Ui.confirm({ title: 'Abrir a Central no navegador?', message: 'É a versão de recuperação, para quando esta Central não abrir. Ela não usa o controle: vai precisar de mouse e teclado.', confirmLabel: 'Abrir', cancelLabel: 'Fazer depois' }).then(function (ok) {
          if (!ok || s.closed) { s.rowList.focus(); return; }
          s.work(function () { return api('/api/hub/launch', {}).then(function () { s.say('Central aberta no navegador do PC. Ela exige mouse e teclado.'); }); }, 'Abrindo…');
        });
      }
      function pause() {
        function set(enabled) { s.work(function () { return api('/api/hub/activity', { enabled: enabled }).then(function (result) { active = result.enabled; s.repaint(); s.say(active ? 'O app voltou a funcionar.' : 'O app está pausado.'); }); }, 'Salvando…'); }
        if (!active) { set(true); return; }
        Ui.confirm({ title: 'Pausar o ' + C.config.brand + '?', message: 'Enquanto estiver pausado, o app não procura jogos nem atende o controle como de costume. Para ativar de novo, volte a esta tela. Ainda não foi confirmado se o controle abre o launcher durante a pausa: se não abrir, use o ícone da bandeja do Windows.', confirmLabel: 'Pausar', cancelLabel: 'Cancelar' }).then(function (ok) {
          if (ok && !s.closed) set(false); else s.rowList.focus();
        });
      }
      function quit() {
        Ui.confirm({ title: 'Sair do ' + C.config.brand + '?', message: 'O app fecha e o controle deixa de abrir o launcher. Para voltar, abra o ' + C.config.brand + ' pelo atalho da área de trabalho ou pelo Menu Iniciar, o que exige mouse ou teclado.', confirmLabel: 'Sair do app', cancelLabel: 'Cancelar', danger: true }).then(function (ok) {
          if (ok && !s.closed) s.work(function () { return api('/api/hub/quit', {}).then(function () { s.say('Fechando o ' + C.config.brand + '…'); }); }, 'Fechando…'); else s.rowList.focus();
        });
      }
      s = S.form({ id: 'central-system', title: 'Sistema', subtitle: 'Atualizações, estado, recuperação e o que fecha ou pausa o app.', origin: origin, small: false, rows: rows });
      return s.done;
    });
  }

  S.addSection({ id: 'tv', label: 'TV e Streemu', hint: function () { var d = S.pc; return d ? (d.tvSetup.paired ? 'TV pareada' : 'Nenhuma TV pareada') : ''; }, open: tvScreen });
  S.addSection({ id: 'system', label: 'Sistema', hint: function () { return 'Atualizações e estado'; }, open: systemScreen });
  C.restartScreens = { updates: updatesScreen };
}());
