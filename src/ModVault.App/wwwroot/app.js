(() => {
  const qs = new URLSearchParams(location.search);
  const given = new URLSearchParams(location.hash.slice(1)).get('key');
  if (given) {
    sessionStorage.setItem('mv_key', given);
    history.replaceState(null, '', location.pathname + location.search);
  }
  const key = sessionStorage.getItem('mv_key') || '';
  const LANGS = ['en', 'tr'];
  let state = null;
  let gameId = localStorage.getItem('mv_game');
  let lastAudit = null;
  let diffTarget = null;
  let editing = null;
  let busy = false;
  let lang = qs.get('lang') || localStorage.getItem('mv_lang') || (navigator.language || 'en').slice(0, 2);
  if (!LANGS.includes(lang)) lang = 'en';
  let theme = qs.get('theme') || localStorage.getItem('mv_theme') || (matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark');
  let dict = {};

  const $ = (id) => document.getElementById(id);
  const t = (key, ...args) => (dict[key] || key).replace(/\{(\d)\}/g, (_, i) => args[i] ?? '');
  const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const maskPath = (p) => String(p || '').replace(/^[A-Za-z]:\\Users\\[^\\]+/i, '%USERPROFILE%');
  const current = () => state?.games.find((g) => g.game.id === gameId) || state?.games[0];

  function toast(msg, isError = false) {
    const el = $('toast');
    el.textContent = msg;
    el.classList.toggle('error', isError);
    el.classList.remove('hidden');
    clearTimeout(el._timer);
    el._timer = setTimeout(() => el.classList.add('hidden'), isError ? 9000 : 4000);
  }

  // Known problems have a code and are shown in the user's language; anything else as the program reported it.
  function problem(data, status) {
    const text = data.code && dict[`err_${data.code}`] ? t(`err_${data.code}`, data.detail) : data.error || data.message || `HTTP ${status}`;
    return new Error(text);
  }

  async function request(url, options = {}) {
    let res;
    try { res = await fetch(url, { ...options, headers: { ...options.headers, 'X-ModVault-Key': key } }); }
    catch { throw new Error(t('err_offline')); }
    if (!res.ok) throw problem(await res.json(), res.status);
    return res;
  }

  async function api(url, method = 'GET', body) {
    const res = await request(url, body === undefined ? { method } : { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    return res.json();
  }

  // Runs one operation at a time, shows that it is working and reports every failure.
  async function run(action) {
    if (busy) return;
    busy = true;
    document.body.classList.add('busy');
    try { await action(); }
    catch (err) { toast(err.message, true); await refresh().catch(() => {}); }
    finally { busy = false; document.body.classList.remove('busy'); }
  }

  const post = (path, body = {}) => api(`/api/games/${current().game.id}/${path}`, 'POST', body);

  async function loadLocale() {
    dict = await (await fetch(`/locales/${lang}.json`)).json();
    document.documentElement.lang = lang;
    $('btnLang').textContent = lang === 'en' ? 'Türkçe' : 'English';
    document.querySelectorAll('[data-i18n]').forEach((el) => { el.textContent = t(el.dataset.i18n); });
    applyTheme();
  }

  function applyTheme() {
    document.documentElement.dataset.theme = theme;
    $('btnTheme').textContent = theme === 'dark' ? t('themeLight') : t('themeDark');
  }

  function confirmAction(text, button) {
    const dialog = $('confirmDialog');
    $('confirmText').textContent = text;
    $('confirmYes').textContent = button;
    dialog.returnValue = 'no';
    dialog.showModal();
    return new Promise((done) => dialog.addEventListener('close', function closed() {
      if (dialog.open) return; // a late event of the previous question
      dialog.removeEventListener('close', closed);
      done(dialog.returnValue === 'yes');
    }));
  }

  const AUDIT = {
    'Staged missing': 'auditStagedMissing', 'Staged SHA-256 mismatch': 'auditStagedChanged',
    'Deployed missing in game dir': 'auditDeployedMissing', 'Deployed external drift': 'auditDeployedChanged',
    'Vanilla backup missing': 'auditBackupMissing', 'Vanilla backup SHA-256 mismatch': 'auditBackupChanged'
  };

  function renderAuditBanner() {
    const el = $('auditBanner');
    el.classList.toggle('hidden', !lastAudit);
    if (!lastAudit) return;
    el.classList.toggle('unhealthy', !lastAudit.isHealthy);
    const items = lastAudit.issues.slice(0, 50).map((issue) => {
      const at = issue.indexOf(': ');
      return `<li>${esc(t(AUDIT[issue.slice(0, at)]))}: <span class="mono">${esc(issue.slice(at + 2))}</span></li>`;
    }).join('');
    const more = lastAudit.issues.length > 50 ? `<li>${esc(t('auditMore', lastAudit.issues.length - 50))}</li>` : '';
    el.innerHTML = `<div><strong>${esc(t(lastAudit.isHealthy ? 'auditHealthy' : 'auditIssues'))}</strong> ${esc(t('auditCounts', lastAudit.stagedChecked, lastAudit.deployedChecked, lastAudit.vanillaChecked))}${items ? `<ul>${items}${more}</ul>` : ''}</div>
      <button id="btnDismissAudit" class="btn btn-sm" aria-label="${esc(t('diffClose'))}">✕</button>`;
    $('btnDismissAudit').addEventListener('click', () => { lastAudit = null; renderAuditBanner(); });
  }

  function modRow(m, i, count) {
    const rules = [[m.requiresMod, 'requiresLabel'], [m.loadAfter, 'afterLabel'], [m.conflictsWith, 'conflictsLabel']]
      .filter(([v]) => v).map(([v, k]) => ` · ${esc(t(k))}: <strong>${esc(v)}</strong>`).join('');
    return `
      <li class="mod-row ${m.enabled ? '' : 'disabled'}">
        <div class="mod-info">
          <div><span class="badge mono">#${m.loadOrder}</span> <strong>${esc(m.name)}</strong> <span class="mono muted">${esc(m.version)}</span></div>
          <div class="muted small">${esc(t('filesLabel', m.fileCount))}${rules}</div>
        </div>
        <div class="mod-actions">
          <button class="btn btn-sm" data-move="-1" data-id="${m.id}" ${i === 0 ? 'disabled' : ''} aria-label="${esc(t('moveUp', m.name))}">▲</button>
          <button class="btn btn-sm" data-move="1" data-id="${m.id}" ${i === count - 1 ? 'disabled' : ''} aria-label="${esc(t('moveDown', m.name))}">▼</button>
          <button class="btn btn-sm" data-rules="${m.id}" aria-label="${esc(t('editRules', m.name))}">${esc(t('btnRules'))}</button>
          <button class="btn btn-sm" data-delete="${m.id}" aria-label="${esc(t('deleteMod', m.name))}">${esc(t('btnDelete'))}</button>
          <button class="btn btn-sm switch ${m.enabled ? 'btn-primary' : ''}" role="switch" aria-checked="${m.enabled}" aria-label="${esc(m.name)}" data-toggle="${m.id}">${esc(t(m.enabled ? 'on' : 'off'))}</button>
        </div>
      </li>`;
  }

  function conflictCard(c, i) {
    const options = [`<option value="">${esc(t('loadOrderAuto'))}</option>`,
      ...c.competingMods.map((m) => `<option value="${esc(m.modId)}" ${c.isOverridden && c.winningModId === m.modId ? 'selected' : ''}>${esc(m.modName)} (#${m.loadOrder})</option>`)].join('');
    return `
      <div class="conflict-card ${c.isOverridden ? 'overridden' : ''}">
        <div class="conflict-head">
          <strong class="mono">${esc(c.relativePath)}</strong>
          <span>${c.isOverridden ? `<span class="badge">${esc(t('overriddenBadge'))}</span> ` : ''}<span class="badge badge-safe">${esc(t('winnerLabel'))}: ${esc(c.winningModName)}</span></span>
        </div>
        <div class="conflict-controls">
          <select class="select-input" data-override-path="${esc(c.relativePath)}" aria-label="${esc(t('winnerFor', c.relativePath))}">${options}</select>
          <button class="btn btn-sm" data-diff-idx="${i}">${esc(t('btnCompareDiff'))}</button>
        </div>
      </div>`;
  }

  const warning = (w) => `<div class="conflict-card"><strong>${esc(w.modName)}</strong>: ${esc(t(`warn_${w.code}`, w.target, w.range, w.found))}</div>`;

  function txRow(tx) {
    const when = new Date(tx.startedUtc).toLocaleString(lang, { dateStyle: 'short', timeStyle: 'short' });
    const text = tx.status !== 'Committed' ? tx.summary
      : tx.kind === 'Rollback' ? t('txRollback', tx.filesRemoved) : t('txDeploy', tx.filesDeployed, tx.filesBackedUp);
    return `<li class="tx-row"><span><span class="badge ${tx.status === 'Committed' ? 'badge-safe' : 'badge-danger'}">${esc(t(`tx${tx.status}`))}</span> ${esc(text)}</span><time class="muted">${esc(when)}</time></li>`;
  }

  function render() {
    if (!state) return;
    const active = current();
    const main = $('studioMain');
    $('toolbar').classList.toggle('hidden', !active);
    $('gamePicker').classList.toggle('hidden', !active);
    renderAuditBanner();

    if (!active) {
      $('kpiStrip').innerHTML = '';
      main.innerHTML = `<section class="card welcome"><h2>${esc(t('emptyTitle'))}</h2><p>${esc(t('emptyGames'))}</p>
        <div><button id="btnFirstGame" class="btn btn-primary">${esc(t('btnAddGame'))}</button> <button id="btnSeed" class="btn">${esc(t('btnSeedSample'))}</button></div></section>`;
      $('btnFirstGame').addEventListener('click', openGameDialog);
      $('btnSeed').addEventListener('click', () => run(async () => { await api('/api/seed-sample', 'POST', {}); await refresh(); toast(t('toastSeeded')); }));
      return;
    }

    const { game, mods, plan, transactions, vanillaBackupCount, deployedCount } = active;
    gameId = game.id;
    $('gameSelect').innerHTML = state.games.map((g) => `<option value="${esc(g.game.id)}" ${g === active ? 'selected' : ''}>${esc(g.game.name)}</option>`).join('');
    $('btnRollback').disabled = deployedCount === 0;
    $('btnDeploy').disabled = mods.length === 0 && deployedCount === 0;

    $('kpiStrip').innerHTML = [['activeMods', `${plan.activeModCount} / ${mods.length}`, ''], ['deployedFiles', deployedCount, ''],
      ['conflictCount', plan.conflicts.length, plan.conflicts.length ? 'val-rust' : ''], ['vanillaSafe', vanillaBackupCount, 'val-safe']]
      .map(([k, v, c]) => `<div class="kpi-card"><span class="kpi-label">${esc(t(k))}</span><strong class="kpi-val ${c}">${v}</strong></div>`).join('');

    const empty = (key) => `<div class="empty-state">${esc(t(key))}</div>`;
    main.innerHTML = `
      <section class="card">
        <h2>${esc(t('loadOrderTitle'))}</h2>
        <p class="muted mono path">${esc(maskPath(game.gameDataDir))}</p>
        ${mods.length ? `<ol class="plain">${mods.map((m, i) => modRow(m, i, mods.length)).join('')}</ol>` : empty('noMods')}
        <h2>${esc(t('journalTitle'))}</h2>
        ${transactions.length ? `<ul class="plain">${transactions.slice(0, 6).map(txRow).join('')}</ul>` : empty('noTransactions')}
      </section>
      <section class="card">
        <h2>${esc(t('conflictsTitle'))}</h2>
        ${plan.conflicts.length ? plan.conflicts.slice(0, 200).map(conflictCard).join('') : empty('noConflicts')}
        ${plan.conflicts.length > 200 ? `<p class="muted">${esc(t('conflictsMore', plan.conflicts.length - 200))}</p>` : ''}
        <h2>${esc(t('depsTitle'))}</h2>
        ${plan.warnings.length ? plan.warnings.map(warning).join('') : empty('noWarnings')}
      </section>`;

    const on = (selector, event, handler) => main.querySelectorAll(selector).forEach((el) => el.addEventListener(event, () => handler(el)));
    const change = (action, message) => run(async () => { await action(); await refresh(); if (message) toast(message); });
    on('[data-toggle]', 'click', (el) => change(() => api(`/api/mods/${el.dataset.toggle}/toggle`, 'POST', {})));
    on('[data-move]', 'click', (el) => {
      const mod = mods.find((m) => m.id === el.dataset.id);
      change(() => api(`/api/mods/${mod.id}/order`, 'POST', { loadOrder: mods.indexOf(mod) + 1 + Number(el.dataset.move) }));
    });
    on('[data-rules]', 'click', (el) => openModDialog(mods.find((m) => m.id === el.dataset.rules)));
    on('[data-delete]', 'click', async (el) => {
      const mod = mods.find((m) => m.id === el.dataset.delete);
      if (await confirmAction(t('confirmDelete', mod.name), t('btnDelete'))) change(() => api(`/api/mods/${mod.id}`, 'DELETE'), t('toastDeleted'));
    });
    on('[data-override-path]', 'change', (el) => change(() => post('overrides', { relativePath: el.dataset.overridePath, winningModId: el.value }), t('toastOverrideSaved')));
    on('[data-diff-idx]', 'click', (el) => run(() => openDiffModal(game.id, plan.conflicts[Number(el.dataset.diffIdx)])));
  }

  async function refresh() {
    state = await api('/api/state');
    render();
  }

  // Dialogs ---------------------------------------------------------------
  const showFormError = (form, message) => { form.querySelector('.form-error').textContent = message; };

  function openGameDialog() {
    $('gameForm').reset();
    showFormError($('gameForm'), '');
    $('gameDialog').showModal();
  }

  $('gameForm').addEventListener('submit', async (ev) => {
    ev.preventDefault();
    try {
      const game = await api('/api/games', 'POST', { name: $('gameName').value, gameDataDir: $('gameFolder').value.replace(/^\s*"|"\s*$/g, '') });
      selectGame(game.id);
      $('gameDialog').close();
      await refresh();
    } catch (err) { showFormError(ev.target, err.message); }
  });

  function openModDialog(mod) {
    editing = mod || null;
    $('modForm').reset();
    showFormError($('modForm'), '');
    $('modFileFields').classList.toggle('hidden', Boolean(mod));
    $('modFile').required = $('modName').required = !mod;
    $('modHeading').textContent = mod ? t('editRules', mod.name) : t('btnAddMod');
    $('modSubmit').textContent = mod ? t('btnSave') : t('btnAdd');
    if (mod) { $('modRequires').value = mod.requiresMod; $('modAfter').value = mod.loadAfter; $('modConflicts').value = mod.conflictsWith; }
    $('modDialog').showModal();
  }

  $('modFile').addEventListener('change', () => {
    const file = $('modFile').files[0];
    if (!file) return;
    // "Better_Swords-v1.2.3.zip" -> "Better Swords" and "1.2.3"
    const base = file.name.replace(/\.zip$/i, '');
    const version = base.match(/[-_ ]v?(\d+(?:\.\d+){1,2})(?=$|[-_ ])/i);
    $('modName').value = (version ? base.slice(0, version.index) : base).replace(/_/g, ' ').replace(/[<>=^~@;,]/g, ' ').trim();
    $('modVersion').value = version ? version[1] : '1.0.0';
  });

  function upload(url, file) {
    return new Promise((done, fail) => {
      const xhr = new XMLHttpRequest();
      const bar = $('modProgress');
      xhr.open('POST', url);
      xhr.setRequestHeader('Content-Type', 'application/zip');
      xhr.setRequestHeader('X-ModVault-Key', key);
      xhr.upload.onprogress = (e) => { if (e.lengthComputable) bar.value = (e.loaded / e.total) * 100; };
      xhr.upload.onload = () => bar.removeAttribute('value'); // unpacking: no known length
      xhr.onerror = () => fail(new Error(t('err_offline')));
      xhr.onload = () => {
        let data = {};
        try { data = JSON.parse(xhr.responseText); } catch { /* reported by status below */ }
        if (xhr.status === 201) done(data); else fail(problem(data, xhr.status));
      };
      bar.value = 0;
      bar.classList.remove('hidden');
      xhr.send(file);
    }).finally(() => $('modProgress').classList.add('hidden'));
  }

  $('modForm').addEventListener('submit', async (ev) => {
    ev.preventDefault();
    if ($('modSubmit').disabled) return;
    $('modSubmit').disabled = true;
    showFormError(ev.target, '');
    try {
      const rules = { requires: $('modRequires').value, after: $('modAfter').value, conflicts: $('modConflicts').value };
      if (editing) {
        await api(`/api/mods/${editing.id}/rules`, 'PUT', { requiresMod: rules.requires, loadAfter: rules.after, conflictsWith: rules.conflicts });
      } else {
        const query = new URLSearchParams({ name: $('modName').value, version: $('modVersion').value, strip: $('modStrip').checked ? '1' : '0', ...rules });
        await upload(`/api/games/${current().game.id}/mods?${query}`, $('modFile').files[0]);
      }
      $('modDialog').close();
      await refresh();
      toast(t(editing ? 'toastRulesSaved' : 'toastModAdded'));
    } catch (err) { showFormError(ev.target, err.message); }
    finally { $('modSubmit').disabled = false; }
  });
  $('modDialog').addEventListener('cancel', (ev) => { if ($('modSubmit').disabled) ev.preventDefault(); });
  document.querySelectorAll('[data-close]').forEach((b) => b.addEventListener('click', () => { if (!$('modSubmit').disabled) b.closest('dialog').close(); }));

  async function openDiffModal(id, conflict) {
    diffTarget = { id, conflict };
    $('diffFilePath').textContent = conflict.relativePath;
    const options = [{ id: 'vanilla', label: t('diffVanilla') }, ...conflict.competingMods.map((m) => ({ id: m.modId, label: `${m.modName} ${m.version} (#${m.loadOrder})` }))]
      .map((o) => `<option value="${esc(o.id)}">${esc(o.label)}</option>`).join('');
    $('diffLeftSelect').innerHTML = $('diffRightSelect').innerHTML = options;
    $('diffLeftSelect').value = conflict.competingMods.find((m) => m.modId !== conflict.winningModId)?.modId || 'vanilla';
    $('diffRightSelect').value = conflict.winningModId;
    $('diffModal').showModal();
    await loadDiff();
  }

  async function loadDiff() {
    const { id, conflict } = diffTarget;
    let diff;
    try {
      diff = await api(`/api/games/${id}/diff`, 'POST', { relativePath: conflict.relativePath, leftModId: $('diffLeftSelect').value, rightModId: $('diffRightSelect').value });
    } catch (err) {
      $('diffStats').innerHTML = '';
      $('diffBody').innerHTML = `<div class="empty-state">${esc(err.message)}</div>`;
      return;
    }
    $('diffStats').innerHTML = diff.isBinary ? '' : `<span class="badge badge-safe">+${diff.addedCount}</span> <span class="badge badge-danger">−${diff.removedCount}</span> <span class="badge badge-rust">~${diff.changedCount}</span>`;
    if (diff.isBinary) { $('diffBody').innerHTML = `<div class="empty-state">${esc(t('diffBinary'))}</div>`; return; }
    const rows = diff.lines.map((l) => `<tr class="${esc(l.kind)}"><td class="ln">${l.leftLineNo ?? ''}</td><td class="left">${esc(l.leftText)}</td><td class="ln">${l.rightLineNo ?? ''}</td><td class="right">${esc(l.rightText)}</td></tr>`).join('');
    $('diffBody').innerHTML = `${diff.isTruncated ? `<p class="muted">${esc(t('diffTruncated'))}</p>` : ''}
      <table class="diff-table"><thead><tr><th colspan="2">${esc(diff.leftLabel)}</th><th colspan="2">${esc(diff.rightLabel)}</th></tr></thead><tbody>${rows}</tbody></table>`;
  }

  // Page buttons ------------------------------------------------------------
  function selectGame(id) { gameId = id; lastAudit = null; localStorage.setItem('mv_game', id); }

  $('btnLang').addEventListener('click', async () => { lang = lang === 'en' ? 'tr' : 'en'; localStorage.setItem('mv_lang', lang); await loadLocale(); render(); });
  $('btnTheme').addEventListener('click', () => { theme = theme === 'dark' ? 'light' : 'dark'; localStorage.setItem('mv_theme', theme); applyTheme(); });
  $('btnAddGame').addEventListener('click', openGameDialog);
  $('btnAddMod').addEventListener('click', () => openModDialog());
  $('gameSelect').addEventListener('change', (ev) => { selectGame(ev.target.value); render(); });
  $('btnAutoSort').addEventListener('click', () => run(async () => {
    try { await post('autosort'); } catch { throw new Error(t('err_cycle')); }
    await refresh(); toast(t('toastAutoSorted'));
  }));
  $('btnAudit').addEventListener('click', () => run(async () => { lastAudit = await post('audit'); renderAuditBanner(); }));
  $('btnDeploy').addEventListener('click', () => run(async () => {
    const r = await post('deploy');
    lastAudit = null;
    await refresh();
    toast(t('toastDeployed', r.filesDeployed) + (r.editedFilesKept ? ` ${t('toastKept', r.editedFilesKept)}` : ''));
  }));
  $('btnRollback').addEventListener('click', async () => {
    if (!await confirmAction(t('confirmRollback', current().game.name), t('btnRollback'))) return;
    run(async () => {
      const r = await post('rollback');
      lastAudit = null;
      await refresh();
      toast(t('toastRolledBack', r.modFilesRemoved, r.vanillaFilesRestored) + (r.editedFilesKept ? ` ${t('toastKept', r.editedFilesKept)}` : ''));
    });
  });
  $('btnRemoveGame').addEventListener('click', async () => {
    const { game } = current();
    if (await confirmAction(t('confirmRemoveGame', game.name), t('btnRemoveGame')))
      run(async () => { await api(`/api/games/${game.id}`, 'DELETE'); lastAudit = null; await refresh(); });
  });
  $('btnMvPackExport').addEventListener('click', () => run(async () => {
    const { game } = current();
    const link = document.createElement('a');
    link.href = URL.createObjectURL(await (await request(`/api/games/${game.id}/mvpack`)).blob());
    link.download = `${game.name.replace(/[<>:"/\\|?*]/g, '_')}.mvpack`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 10000);
  }));
  $('btnMvPackImport').addEventListener('click', () => $('mvPackInput').click());
  $('mvPackInput').addEventListener('change', (ev) => run(async () => {
    const file = ev.target.files[0];
    if (!file) return;
    try {
      if (file.size > 5 * 1024 * 1024) throw new Error(t('err_packInvalid'));
      const bytes = new Uint8Array(await file.arrayBuffer());
      let bin = '';
      for (const b of bytes) bin += String.fromCharCode(b);
      const r = await post('mvpack', { packBase64: btoa(bin) });
      await refresh();
      toast(t('toastPack', r.modsMatched, r.overridesApplied) + (r.missingMods.length ? ` ${t('toastPackMissing', r.missingMods.join(', '))}` : ''));
    } finally { ev.target.value = ''; }
  }));
  $('btnCloseDiff').addEventListener('click', () => $('diffModal').close());
  $('diffLeftSelect').addEventListener('change', loadDiff);
  $('diffRightSelect').addEventListener('change', loadDiff);

  loadLocale().then(refresh).catch((err) => {
    $('studioMain').innerHTML = `<section class="card welcome"><p>${esc(err.message)}</p></section>`;
  });
})();
