/* global $, api, focusControl, playMenuSound, syncPointer, refresh, focusSelectedGame, message, pickPath */
/* Configurações avançadas no launcher do PC: pastas, Steam, inicialização e revisão do primeiro uso. */
(function () {
  'use strict';
  if (typeof document === 'undefined' || !document.getElementById('advanced')) return;
  var library = null, integration = null, pc = null, busy = false;
  function el(tag, cls, text) { var n = document.createElement(tag); if (cls) n.className = cls; if (text !== undefined) n.textContent = text; return n; }
  function note(text) { SPNotices.show($('advLibraryNote'), text); }
  function render() {
    if (library) {
      var games = library.games.filter(function (g) { return g.enabled; }), steam = games.filter(function (g) { return g.origin === 'Steam'; });
      $('advSteam').textContent = library.preferences.steam === false ? 'Busca da Steam desligada.' : steam.length ? 'Steam: ' + steam.length + (steam.length === 1 ? ' jogo' : ' jogos') + ' · ' + games.length + ' no total.' : 'Nenhum jogo da Steam encontrado. Adicione a pasta da biblioteca Steam abaixo.';
      var host = $('advFolders'), focused = document.activeElement && host.contains(document.activeElement) ? document.activeElement.dataset.path : null; host.textContent = '';
      if (!library.folders.length) host.append(el('p', 'setting-note', 'Nenhuma pasta adicionada.'));
      library.folders.forEach(function (folder) {
        var row = el('div', 'adv-folder' + (folder.available ? '' : ' missing'));
        row.append(el('span', 'adv-folder-path', folder.path), el('span', 'adv-folder-state', folder.available ? 'observando' : 'indisponível'));
        var remove = el('button', '', 'Remover'); remove.dataset.path = folder.path; remove.onclick = function () { saveFolders(library.preferences.folders.filter(function (f) { return f.path !== folder.path; })); };
        row.append(remove); host.append(row); if (focused === folder.path) focusControl(remove);
      });
      $('advSteamToggle').setAttribute('aria-pressed', String(library.preferences.steam !== false));
      $('advAuto').setAttribute('aria-pressed', String(library.preferences.automatic !== false));
      var interval = $('advInterval'); $('advInterval').hidden = library.preferences.automatic === false;
      if (!interval.children.length) [1, 5, 15, 30].forEach(function (minutes) {
        var b = el('button', 'adv-chip', minutes + ' min'); b.dataset.minutes = minutes; b.onclick = function () { save({ intervalMinutes: minutes }); }; interval.append(b);
      });
      Array.prototype.forEach.call(interval.children, function (b) { b.setAttribute('aria-pressed', String(Number(b.dataset.minutes) === library.preferences.intervalMinutes)); });
    }
    if (pc) $('advRestoreTv').setAttribute('aria-pressed', String(!!pc.preferences.restoreTvState));
    if (integration) {
      $('advStartup').setAttribute('aria-pressed', String(!!integration.startWithWindows));
      $('advDesktop').setAttribute('aria-pressed', String(!!integration.desktopShortcut));
      $('advGuide').setAttribute('aria-pressed', String(integration.blockSteamGuide !== false));
      $('advGuideNote').textContent = integration.blockSteamGuide === false ? 'Desligado: o botão do controle pode abrir o Steam.' : integration.steamGuideNote || 'O Big Picture do Steam é fechado se abrir por cima do launcher ou do jogo.';
    }
  }
  async function guarded(task, text) {
    if (busy) return; busy = true; if (text) note(text);
    try { await task(); playMenuSound('confirm'); }
    catch (e) {
      if (typeof SPDiagnostics !== 'undefined') SPDiagnostics.report('advanced-action-failed', e);
      note(e.message);
      // Outra tela (a Central, ou o Gerenciar biblioteca) salvou antes: relê o estado para a próxima tentativa partir do que está salvo.
      // As configurações do PC (pc-settings) também têm revisão: a Central do controle pode ter mudado o tipo de controle antes.
      if (e && e.code === 'stale-revision') { try { library = await api('/api/hub'); } catch (_) { } try { pc = await api('/api/hub/pc-settings'); } catch (_) { } }
    } finally { busy = false; render(); }
  }
  function save(change) { return guarded(async function () { library = await api('/api/hub/settings', Object.assign({}, library.preferences, change)); note('Salvo. Biblioteca atualizada.'); }, 'Salvando…'); }
  function saveFolders(folders) { return guarded(async function () { library = await api('/api/hub/settings', Object.assign({}, library.preferences, { folders: folders })); note('Pastas atualizadas. ' + library.games.filter(function (g) { return g.enabled; }).length + ' jogos na biblioteca.'); }, 'Procurando jogos…'); }
  function setIntegration(change) { return guarded(async function () { integration = await api('/api/hub/integration', change); }); }
  async function open() {
    $('options').hidden = true; $('advanced').hidden = false; syncPointer(); focusControl($('closeAdvanced'));
    note('Carregando…');
    try { var results = await Promise.all([api('/api/hub'), api('/api/hub/integration'), api('/api/hub/pc-settings')]); library = results[0]; integration = results[1]; pc = results[2]; note(''); }
    catch (e) { note(e.message); }
    // Entrada da TV só quando o Windows vê alguma tela Samsung (gatilho, não prova de TV Tizen).
    api('/api/hub/setup').then(function (s) { $('advTvSection').hidden = !(s.samsungOffer && s.samsungOffer.screens.length); }).catch(function () { $('advTvSection').hidden = true; });
    render(); focusControl($('advAddFolder'));
  }
  function close() { $('advanced').hidden = true; $('options').hidden = false; syncPointer(); focusControl($('advancedSettings')); }
  $('advancedSettings').onclick = open;
  $('closeAdvanced').onclick = close;
  $('advAddFolder').onclick = function () {
    if (busy || !library) return;
    guarded(async function () {
      var picked = await pickPath({ kind: 'folder', title: 'Adicionar pasta de jogos' }); if (!picked) { note(''); return; }
      if (library.preferences.folders.some(function (f) { return f.path.toLowerCase() === picked.toLowerCase(); })) { note('Essa pasta já está na lista.'); return; }
      note('Procurando jogos…');
      library = await api('/api/hub/settings', Object.assign({}, library.preferences, { folders: library.preferences.folders.concat([{ path: picked, enabled: true }]) }));
      note('Pasta adicionada. ' + library.games.filter(function (g) { return g.enabled; }).length + ' jogos na biblioteca.');
    });
  };
  $('advScan').onclick = function () { if (library) guarded(async function () { library = await api('/api/hub/scan', {}); note('Busca concluída. ' + library.games.filter(function (g) { return g.enabled; }).length + ' jogos na biblioteca.'); }, 'Procurando jogos…'); };
  $('advSteamToggle').onclick = function () { if (library) save({ steam: library.preferences.steam === false }); };
  $('advAuto').onclick = function () { if (library) save({ automatic: library.preferences.automatic === false }); };
  // Mesma preferência da Central (RestoreTvState): só muda o fim da sessão; gravada pelo endpoint que preserva o resto.
  $('advRestoreTv').onclick = function () {
    if (!pc) return;
    guarded(async function () {
      var next = Object.assign({}, pc.preferences, { restoreTvState: !pc.preferences.restoreTvState });
      await api('/api/hub/pc-settings', next); pc = await api('/api/hub/pc-settings');
      note(pc.preferences.restoreTvState ? 'A TV volta a desligar ao terminar o jogo.' : 'A TV continua ligada ao terminar o jogo.');
    });
  };
  $('advStartup').onclick = function () { if (integration) setIntegration({ startWithWindows: !integration.startWithWindows }); };
  $('advDesktop').onclick = function () { if (integration) setIntegration({ desktopShortcut: !integration.desktopShortcut }); };
  $('advGuide').onclick = function () { if (integration) setIntegration({ blockSteamGuide: integration.blockSteamGuide === false }); };
  $('advReview').onclick = async function () {
    $('advanced').hidden = true; $('options').hidden = true;
    if (window.SPFirstRun && await window.SPFirstRun.start(true)) { try { await refresh(); } catch (_) { } focusSelectedGame(); }
    else { $('options').hidden = false; focusControl($('advancedSettings')); }
  };
  $('advTv').onclick = async function () {
    $('advanced').hidden = true; $('options').hidden = true;
    if (window.SPFirstRun && await window.SPFirstRun.openTv()) focusSelectedGame();
    else { $('options').hidden = false; focusControl($('advancedSettings')); }
  };
  $('advCentral').onclick = function () { guarded(async function () { await api('/api/hub/launch', {}); note('Central aberta no navegador do PC (recuperação). Ela exige mouse e teclado.'); }); };
  $('advDiagnostics').onclick = function () { guarded(async function () { await api('/api/hub/diagnostics/open', {}); note('Relatório preparado. A pasta de relatórios foi aberta no PC.'); }); };
  window.SPAdvanced = { close: close, get open() { return !$('advanced').hidden; } };
}());
