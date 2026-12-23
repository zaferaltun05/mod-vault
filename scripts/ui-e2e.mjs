#!/usr/bin/env node
/**
 * Uses ModVault like a person would, in a real headless browser: adds a game and a mod, applies, compares, restores.
 * node scripts/ui-e2e.mjs [path to ModVault.exe] [--shots]   BROWSER=<path> chooses the browser. No npm packages needed.
 */
import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { tmpdir } from 'node:os';
import net from 'node:net';
import { crc32 } from 'node:zlib';

const repoRoot = resolve(import.meta.dirname, '..');
const appExe = process.argv.slice(2).find((a) => !a.startsWith('--')) || join(repoRoot, 'src', 'ModVault.App', 'bin', 'Release', 'net10.0', 'ModVault.exe');

function findBrowser() {
  const candidates = [
    process.env.BROWSER,
    'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
  ].filter(Boolean);
  for (const c of candidates) {
    if (existsSync(c)) return c;
  }
  throw new Error('Headless Edge/Chrome not found.');
}

function freePort() {
  return new Promise((res, rej) => {
    const s = net.createServer();
    s.listen(0, '127.0.0.1', () => {
      const p = s.address().port;
      s.close(() => res(p));
    });
    s.on('error', rej);
  });
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function waitForHttp(url, timeoutMs = 15000) {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    try {
      const r = await fetch(url);
      if (r.ok) return r;
    } catch {}
    await sleep(150);
  }
  throw new Error(`Timed out waiting for ${url}`);
}

class CdpClient {
  constructor(wsUrl) {
    this.ws = new WebSocket(wsUrl);
    this.id = 0;
    this.pending = new Map();
    this.errors = [];
  }
  async connect() {
    await new Promise((res, rej) => {
      this.ws.addEventListener('open', res, { once: true });
      this.ws.addEventListener('error', rej, { once: true });
    });
    this.ws.addEventListener('message', (ev) => {
      const msg = JSON.parse(ev.data.toString());
      if (msg.id && this.pending.has(msg.id)) {
        const { res, rej } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) rej(new Error(msg.error.message));
        else res(msg.result);
      } else if (msg.method === 'Runtime.exceptionThrown') {
        this.errors.push(`JS Exception: ${JSON.stringify(msg.params.exceptionDetails)}`);
      } else if (msg.method === 'Log.entryAdded' && msg.params.entry.level === 'error') {
        this.errors.push(`Console Error: ${msg.params.entry.text}`);
      }
    });
  }
  send(method, params = {}) {
    const id = ++this.id;
    return new Promise((res, rej) => {
      this.pending.set(id, { res, rej });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }
  async eval(expression) {
    const r = await this.send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (r.exceptionDetails) throw new Error(`Eval error: ${JSON.stringify(r.exceptionDetails)}`);
    return r.result?.value;
  }
  async waitFor(fnExpr, timeoutMs = 8000) {
    const start = Date.now();
    while (Date.now() - start < timeoutMs) {
      const ok = await this.eval(`Boolean(${fnExpr})`);
      if (ok) return;
      await sleep(120);
    }
    const seen = await this.eval(`document.getElementById("toast").textContent + " / open dialog: " + (document.querySelector("dialog[open]")?.innerText ?? "none")`);
    throw new Error(`Timed out waiting for condition: ${fnExpr}\nThe page shows: ${seen}`);
  }
  close() {
    try { this.ws.close(); } catch {}
  }
}

let assertions = 0;
function assert(cond, msg) {
  if (!cond) throw new Error(`ASSERTION FAILED: ${msg}`);
  assertions++;
}

// A ZIP without compression is short enough to write by hand.
function storedZip(files) {
  const parts = [], central = [];
  let offset = 0;
  for (const [name, text] of Object.entries(files)) {
    const n = Buffer.from(name), d = Buffer.from(text);
    const head = Buffer.alloc(26);
    head.writeUInt16LE(20, 0); head.writeUInt16LE(0x800, 2); head.writeUInt32LE(crc32(d), 10);
    head.writeUInt32LE(d.length, 14); head.writeUInt32LE(d.length, 18); head.writeUInt16LE(n.length, 22);
    parts.push(Buffer.from('PK\x03\x04'), head, n, d);
    const tail = Buffer.alloc(14);
    tail.writeUInt32LE(offset, 10);
    central.push(Buffer.from('PK\x01\x02'), Buffer.from([20, 0]), head, tail, n);
    offset += 30 + n.length + d.length;
  }
  const dir = Buffer.concat(central), end = Buffer.alloc(18), count = Object.keys(files).length;
  end.writeUInt16LE(count, 4); end.writeUInt16LE(count, 6); end.writeUInt32LE(dir.length, 8); end.writeUInt32LE(offset, 12);
  return Buffer.concat([...parts, dir, Buffer.from('PK\x05\x06'), end]);
}

async function main() {
  if (!existsSync(appExe)) {
    throw new Error(`ModVault.exe not found at ${appExe}. Build Release first.`);
  }
  const browserBin = findBrowser();
  const appPort = await freePort();
  const cdpPort = await freePort();
  const runId = `mv-e2e-${process.pid}-${Date.now()}`;
  const vaultDir = join(tmpdir(), `${runId}-vault`);
  const profileDir = join(tmpdir(), `${runId}-edge`);
  mkdirSync(vaultDir, { recursive: true });
  mkdirSync(profileDir, { recursive: true });
  const gameDir = join(tmpdir(), `${runId}-Oyun Şövalye`);
  mkdirSync(gameDir);
  writeFileSync(join(gameDir, 'hud.xml'), 'VANILLA');
  const modZip = join(tmpdir(), `${runId}-Better_HUD-v1.2.0.zip`);
  writeFileSync(modZip, storedZip({ 'hud.xml': 'MODDED', 'ışık.txt': 'ğüşiöç' }));

  const appProc = spawn(appExe, ['--port', String(appPort), '--no-browser', '--vault', vaultDir], {
    stdio: ['ignore', 'pipe', 'ignore'],
    windowsHide: true,
  });
  let output = '';
  appProc.stdout.on('data', (d) => { output += d; });

  const browserProc = spawn(browserBin, [
    '--headless=new',
    '--disable-gpu',
    '--no-first-run',
    '--no-default-browser-check',
    `--remote-debugging-port=${cdpPort}`,
    `--user-data-dir=${profileDir}`,
    '--window-size=1440,1000',
    'about:blank',
  ], { stdio: 'ignore', windowsHide: true });

  let cdp = null;
  try {
    await waitForHttp(`http://127.0.0.1:${appPort}/`);
    const launchUrl = output.match(/http:\S+key=\w+/)[0];
    await waitForHttp(`http://127.0.0.1:${cdpPort}/json/list`);

    const targets = await (await fetch(`http://127.0.0.1:${cdpPort}/json/list`)).json();
    const pageTarget = targets.find((t) => t.type === 'page');
    assert(Boolean(pageTarget?.webSocketDebuggerUrl), 'Found CDP page target');

    cdp = new CdpClient(pageTarget.webSocketDebuggerUrl);
    await cdp.connect();
    await cdp.send('Page.enable');
    await cdp.send('Runtime.enable');
    await cdp.send('Log.enable');
    await cdp.send('DOM.enable');
    await cdp.send('Browser.setDownloadBehavior', { behavior: 'deny' });

    const text = (sel) => cdp.eval(`document.querySelector(${JSON.stringify(sel)}).innerText`);
    const click = (sel) => cdp.eval(`document.querySelector(${JSON.stringify(sel)}).click()`);
    const fill = (id, value) => cdp.eval(`document.getElementById(${JSON.stringify(id)}).value = ${JSON.stringify(value)}`);
    const idle = () => cdp.waitFor(`!document.body.classList.contains('busy')`);
    const kpi = (n) => cdp.eval(`document.querySelectorAll('.kpi-val')[${n}].textContent.trim()`);
    const size = (width, height, scale = 1) => cdp.send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: scale, mobile: false });
    const shot = async (name) => {
      if (!process.argv.includes('--shots')) return;
      await cdp.eval(`document.getElementById('toast').classList.add('hidden')`);
      const { data } = await cdp.send('Page.captureScreenshot', { format: 'png' });
      writeFileSync(join(repoRoot, 'docs', 'screenshots', name), Buffer.from(data, 'base64'));
    };
    // Text must stay inside the window and every control needs a name, in both languages and themes.
    const checkLayout = async (where) => {
      for (const [w, h, scale] of [[1440, 1000, 1], [1024, 700, 1.5], [390, 800, 2]]) {
        await size(w, h, scale);
        const bad = await cdp.eval(`(() => {
          const wide = document.documentElement.scrollWidth > innerWidth + 1;
          const visible = [...document.querySelectorAll('button,a,input,select')].filter((e) => e.offsetParent);
          const nameless = visible.filter((e) => !(e.textContent.trim() || e.getAttribute('aria-label') || e.labels?.length)).length;
          const raw = [...document.querySelectorAll('body *')].filter((e) => !e.children.length && /^(btn|err_|warn_|tx|toast|audit)[A-Z_]\\w*$/.test(e.textContent.trim())).length;
          return wide || nameless || raw ? JSON.stringify({ wide, nameless, raw }) : '';
        })()`);
        assert(!bad, `${where} at ${w}px: ${bad}`);
      }
      await size(1440, 1000);
    };

    // 1. An empty vault explains what to do
    await cdp.send('Page.navigate', { url: `http://127.0.0.1:${appPort}/?lang=en` });
    await cdp.waitFor(`document.body.innerText.includes('not signed in')`);
    await cdp.send('Page.navigate', { url: launchUrl });
    await cdp.waitFor(`document.querySelector('.welcome button') && !location.hash && !document.cookie`);
    await cdp.eval(`localStorage.setItem('mv_lang', 'en'); localStorage.setItem('mv_theme', 'dark'); location.reload()`);
    await cdp.waitFor(`document.readyState === 'complete' && document.querySelector('.welcome button') && document.documentElement.dataset.theme === 'dark'`);
    await cdp.waitFor(`document.querySelector('.welcome')`);
    await checkLayout('empty page');

    // 2. Wrong folder: the dialog stays open and explains; right folder: the game appears
    await click('#btnFirstGame');
    await fill('gameName', 'Şövalye');
    await fill('gameFolder', join(gameDir, 'yok'));
    await click('#gameForm .btn-primary');
    await cdp.waitFor(`document.querySelector('#gameForm .form-error').textContent.includes('does not exist')`);
    await fill('gameFolder', `"${gameDir}"`);
    await click('#gameForm .btn-primary');
    await cdp.waitFor(`document.querySelectorAll('.kpi-val').length === 4 && !document.getElementById('gameDialog').open`);

    // 3. Add a mod from a file; name and version come from the file name
    await click('#btnAddMod');
    const { root } = await cdp.send('DOM.getDocument');
    const { nodeId } = await cdp.send('DOM.querySelector', { nodeId: root.nodeId, selector: '#modFile' });
    await cdp.send('DOM.setFileInputFiles', { nodeId, files: [modZip] });
    await cdp.waitFor(`document.getElementById('modVersion').value === '1.2.0'`);
    await fill('modName', '<img src=x onerror=alert(1)>');
    await click('#modSubmit');
    await cdp.waitFor(`document.querySelector('#modForm .form-error').textContent.includes('cannot contain')`);
    await fill('modName', 'Better HUD');
    await click('#modSubmit');
    await cdp.waitFor(`document.querySelectorAll('.mod-row').length === 1`);

    // 4. Apply, then restore after a confirmation: the real files change
    await click('#btnDeploy');
    await cdp.waitFor(`document.querySelectorAll('.kpi-val')[1].textContent.trim() === '2'`);
    assert(readFileSync(join(gameDir, 'hud.xml'), 'utf8') === 'MODDED' && existsSync(join(gameDir, 'ışık.txt')), 'Mod files are in the game folder');
    await idle();
    await click('#btnRollback');
    await click('#confirmDialog [value=no]');
    assert(readFileSync(join(gameDir, 'hud.xml'), 'utf8') === 'MODDED', 'Cancelling changes nothing');
    await click('#btnRollback');
    await click('#confirmYes');
    await cdp.waitFor(`document.querySelectorAll('.kpi-val')[1].textContent.trim() === '0'`);
    assert(readFileSync(join(gameDir, 'hud.xml'), 'utf8') === 'VANILLA' && !existsSync(join(gameDir, 'ışık.txt')), 'Original files are back');
    await idle();

    // 5. Remove the game; its folder stays
    await click('#btnRemoveGame');
    await click('#confirmYes');
    await cdp.waitFor(`document.querySelector('.welcome')`);
    assert(existsSync(join(gameDir, 'hud.xml')), 'The game folder is untouched');
    await idle();

    // 6. Sample data: conflicts, comparison and a choice for one file
    await click('#btnSeed');
    await cdp.waitFor(`document.querySelectorAll('.mod-row').length === 3`);
    await idle();
    assert(await kpi(2) === '2', 'Two conflicting files');
    await shot('modvault-dark-en.png');
    await click('[data-diff-idx="0"]');
    await cdp.waitFor(`document.querySelectorAll('.diff-table tbody tr').length > 0`);
    const diff = await text('#diffBody');
    assert(diff.includes('Shadows=Ultra') && diff.includes('Shadows=High'), 'The comparison shows both versions');
    await shot('modvault-compare-en.png');
    await checkLayout('comparison');
    await cdp.eval(`(() => { const s = document.getElementById('diffLeftSelect'); s.value = 'vanilla'; s.dispatchEvent(new Event('change')); })()`);
    await cdp.waitFor(`document.getElementById('diffBody').innerText.includes('Shadows=Medium')`);
    await click('#btnCloseDiff');
    await idle();
    await cdp.eval(`(() => { const s = document.querySelector('[data-override-path="config/graphics.ini"]'); s.value = s.options[1].value; s.dispatchEvent(new Event('change')); })()`);
    await cdp.waitFor(`document.querySelector('.conflict-card.overridden')`);
    await idle();

    // 7. Order: the first mod cannot go up; moving the last one up changes the list
    assert(await cdp.eval(`document.querySelector('[data-move="-1"]').disabled`), 'The first mod cannot move up');
    await cdp.eval(`[...document.querySelectorAll('[data-move="-1"]')].at(-1).click()`);
    await cdp.waitFor(`document.querySelectorAll('.mod-row')[1].innerText.includes('Dark UI')`);
    await idle();
    await click('#btnAutoSort');
    await cdp.waitFor(`document.querySelectorAll('.mod-row')[2].innerText.includes('Dark UI')`);
    await idle();

    // 8. Switching off a required mod shows the broken rule
    await click('[data-toggle]');
    await cdp.waitFor(`document.getElementById('studioMain').innerText.includes('needs Core Framework')`);
    await idle();
    await click('[data-toggle]');
    await cdp.waitFor(`document.getElementById('studioMain').innerText.includes('All rules are met')`);
    await idle();

    // 9. An exported profile is a ZIP and can be imported again
    const profile = await cdp.eval(`(async () => {
      const make = URL.createObjectURL;
      const blob = new Promise((done) => { URL.createObjectURL = (b) => { done(b); return make(b); }; });
      document.getElementById('btnMvPackExport').click();
      const file = new File([await blob], 'p.mvpack');
      URL.createObjectURL = make;
      const list = new DataTransfer();
      list.items.add(file);
      while (document.body.classList.contains('busy')) await new Promise((r) => setTimeout(r, 50));
      const input = document.getElementById('mvPackInput');
      input.files = list.files;
      input.dispatchEvent(new Event('change'));
      return file.size;
    })()`);
    assert(profile > 300, 'The profile has content');
    await cdp.waitFor(`document.getElementById('toast').textContent.includes('Profile applied to 3 mod(s) with 1 file choice(s)')`);
    await idle();

    // 10. Check files, Turkish, light theme, every size
    await click('#btnAudit');
    await cdp.waitFor(`!document.getElementById('auditBanner').classList.contains('hidden')`);
    assert((await text('#auditBanner')).includes('All files are intact'), 'The check finds no damage');
    await idle();
    await checkLayout('sample, English, dark');
    await click('#btnLang');
    await cdp.waitFor(`document.documentElement.lang === 'tr' && document.getElementById('btnDeploy').textContent === 'Modları uygula'`);
    await click('#btnTheme');
    assert(await cdp.eval(`document.documentElement.dataset.theme`) === 'light', 'Light theme');
    await checkLayout('sample, Turkish, light');
    await shot('modvault-light-tr.png');

    // 11. The only error the browser may log is the refused input of steps 1 to 3
    cdp.errors = cdp.errors.filter((e) => !/status of 40[01]/.test(e));
    assert(cdp.errors.length === 0, `Zero console/runtime errors (got: ${cdp.errors.join('; ')})`);

    console.log(`E2E_UI_PASS: ${assertions} real headless browser assertions passed (0 JS errors).`);
  } finally {
    cdp?.close();
    try { browserProc.kill(); } catch {}
    try { appProc.kill(); } catch {}
    await sleep(300);
    for (const f of [gameDir, modZip]) { try { rmSync(f, { recursive: true, force: true }); } catch {} }
    try { rmSync(vaultDir, { recursive: true, force: true }); } catch {}
    try { rmSync(profileDir, { recursive: true, force: true }); } catch {}
  }
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
