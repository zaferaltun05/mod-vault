(() => {
  const qs = new URLSearchParams(location.search);
  let state = null;
  let lang = qs.get('lang') || localStorage.getItem('mv_lang') || 'en';
  let theme = qs.get('theme') || localStorage.getItem('mv_theme') || 'dark';
  let dict = {};

  const $ = (id) => document.getElementById(id);
  const t = (k) => dict[k] || k;
  const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const maskPath = (p) => String(p || '').replace(/^[A-Za-z]:\\Users\\[^\\]+/i, '%USERPROFILE%');

  function toast(msg) {
    const el = $('toast');
    el.textContent = msg;
    el.classList.remove('hidden');
    setTimeout(() => el.classList.add('hidden'), 3000);
  }

  async function api(url, opts = {}) {
    const headers = opts.body ? { 'Content-Type': 'application/json' } : {};
    const res = await fetch(url, { ...opts, headers });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
    return data;
  }

  async function loadLocale() {
    dict = await (await fetch(`/locales/${lang}.json`)).json();
    document.documentElement.lang = lang;
    $('btnLang').textContent = lang.toUpperCase();
    document.querySelectorAll('[data-i18n]').forEach((el) => {
      const k = el.getAttribute('data-i18n');
      if (dict[k]) el.textContent = dict[k];
    });
    applyTheme();
  }

  function applyTheme() {
    document.documentElement.setAttribute('data-theme', theme);
    $('btnTheme').textContent = theme === 'dark' ? t('themeDark') : t('themeLight');
  }

  function render() {
    if (!state) return;
    const active = state.games[0];
    const kpi = $('kpiStrip');
    const main = $('studioMain');

    if (!active) {
      $('btnManifest').classList.add('hidden');
      $('btnDeploy').classList.add('hidden');
      $('btnRollback').classList.add('hidden');
      kpi.innerHTML = '';
      main.innerHTML = `<div class="card" style="grid-column:1/-1"><div class="empty-state">${esc(t('emptyGames'))}</div></div>`;
      return;
    }

    const { game, mods, plan, vanillaBackupCount, deployedCount } = active;
    $('btnManifest').classList.remove('hidden');
    $('btnManifest').href = `/api/games/${game.id}/manifest`;
    $('btnDeploy').classList.remove('hidden');
    $('btnRollback').classList.remove('hidden');

    kpi.innerHTML = `
      <div class="kpi-card"><span class="kpi-label">${esc(t('activeMods'))}</span><strong class="kpi-val">${plan.activeModCount} / ${mods.length}</strong></div>
      <div class="kpi-card"><span class="kpi-label">${esc(t('deployedFiles'))}</span><strong class="kpi-val">${deployedCount}</strong></div>
      <div class="kpi-card"><span class="kpi-label">${esc(t('conflictCount'))}</span><strong class="kpi-val val-rust">${plan.conflicts.length}</strong></div>
      <div class="kpi-card"><span class="kpi-label">${esc(t('vanillaSafe'))}</span><strong class="kpi-val val-safe">${vanillaBackupCount}</strong></div>
    `;

    const modsHtml = mods.map((m) => `
      <div class="mod-row ${m.enabled ? '' : 'disabled'}">
        <div>
          <div>
            <span class="badge mono">#${m.loadOrder}</span>
            <strong>${esc(m.name)}</strong>
            <span class="mono muted">v${esc(m.version)}</span>
            <span class="badge">${esc(m.category)}</span>
          </div>
          <div class="muted" style="font-size:0.76rem;margin-top:3px">
            ${m.fileCount} files · SHA256 ${esc(m.archiveSha256.slice(0, 12))}…
            ${m.requiresMod ? ` · requires: <strong>${esc(m.requiresMod)}</strong>` : ''}
          </div>
        </div>
        <div class="mod-actions">
          <button class="btn btn-sm" data-up="${m.id}" data-order="${m.loadOrder}">▲</button>
          <button class="btn btn-sm" data-down="${m.id}" data-order="${m.loadOrder}">▼</button>
          <button class="btn btn-sm ${m.enabled ? 'btn-primary' : ''}" data-toggle="${m.id}">${m.enabled ? 'ON' : 'OFF'}</button>
        </div>
      </div>
    `).join('');

    const conflictsHtml = plan.conflicts.length
      ? plan.conflicts.map((c) => `
          <div class="conflict-card">
            <div class="mono"><strong>${esc(c.relativePath)}</strong></div>
            <div style="margin-top:4px">
              Winner: <span class="badge badge-safe">${esc(c.winningModName)}</span>
              · Overwrites: ${c.competingModNames.filter((n) => n !== c.winningModName).map((n) => `<span class="badge badge-rust">${esc(n)}</span>`).join(' ')}
            </div>
          </div>
        `).join('')
      : `<div class="empty-state">${esc(t('noConflicts'))}</div>`;

    const warningsHtml = plan.warnings.length
      ? plan.warnings.map((w) => `<div class="conflict-card"><strong>${esc(w.modName)}</strong>: ${esc(w.message)}</div>`).join('')
      : `<div class="empty-state" style="border-color:var(--safe);color:var(--safe)">${esc(t('noWarnings'))}</div>`;

    main.innerHTML = `
      <section class="card">
        <h2>${esc(t('loadOrderTitle'))}</h2>
        <div class="muted mono" style="margin-bottom:10px">${esc(game.name)} (${esc(game.profileName)}) · ${esc(maskPath(game.gameDataDir))}</div>
        ${modsHtml}
      </section>
      <section class="card">
        <h2>${esc(t('conflictsTitle'))}</h2>
        ${conflictsHtml}
        <h2 style="margin-top:16px">${esc(t('depsTitle'))}</h2>
        ${warningsHtml}
      </section>
    `;

    main.querySelectorAll('[data-toggle]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        await api(`/api/mods/${btn.getAttribute('data-toggle')}/toggle`, { method: 'POST', body: '{}' });
        await refresh();
      });
    });
    main.querySelectorAll('[data-up]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const cur = Number(btn.getAttribute('data-order'));
        await api(`/api/mods/${btn.getAttribute('data-up')}/order`, { method: 'POST', body: JSON.stringify({ loadOrder: Math.max(1, cur - 1) }) });
        await refresh();
      });
    });
    main.querySelectorAll('[data-down]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        const cur = Number(btn.getAttribute('data-order'));
        await api(`/api/mods/${btn.getAttribute('data-down')}/order`, { method: 'POST', body: JSON.stringify({ loadOrder: cur + 1 }) });
        await refresh();
      });
    });
  }

  async function refresh() {
    state = await api('/api/state');
    render();
  }

  $('btnLang').addEventListener('click', async () => { lang = lang === 'en' ? 'tr' : 'en'; localStorage.setItem('mv_lang', lang); await loadLocale(); render(); });
  $('btnTheme').addEventListener('click', () => { theme = theme === 'dark' ? 'light' : 'dark'; localStorage.setItem('mv_theme', theme); applyTheme(); });
  $('btnSeed').addEventListener('click', async () => { await api('/api/seed-sample', { method: 'POST', body: '{}' }); await refresh(); toast('Sample Armory created & deployed.'); });
  $('btnDeploy').addEventListener('click', async () => {
    const g = state?.games?.[0]?.game;
    if (!g) return;
    const r = await api(`/api/games/${g.id}/deploy`, { method: 'POST', body: '{}' });
    await refresh();
    toast(r.message);
  });
  $('btnRollback').addEventListener('click', async () => {
    const g = state?.games?.[0]?.game;
    if (!g) return;
    const r = await api(`/api/games/${g.id}/rollback`, { method: 'POST', body: '{}' });
    await refresh();
    toast(r.message);
  });

  (async () => { await loadLocale(); await refresh(); })();
})();
