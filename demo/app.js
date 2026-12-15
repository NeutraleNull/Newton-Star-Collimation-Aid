// Web demo UI: talks to the simulation engine (module worker, main-thread fallback)
// and draws the plugin view. Strings live in i18n.js.
import { STRINGS } from './i18n.js';

const $ = (id) => document.getElementById(id);
const root = document.documentElement;
const cssVar = (n) => getComputedStyle(root).getPropertyValue(n).trim();
const COL = {
  prim: cssVar('--prim') || '#dc9440', sec: cssVar('--sec') || '#3fa2d6', cam: cssVar('--cam') || '#d46fb4',
  ink: cssVar('--ink') || '#e7e2d6', ink2: cssVar('--ink-2') || '#c9c6bd', mute: cssVar('--mute') || '#9aa1b3',
  line: cssVar('--line') || '#283149', well: cssVar('--well') || '#05070b', deck: cssVar('--deck') || '#151b29',
  night: cssVar('--night') || '#0f1420', ok: cssVar('--ok') || '#7cc495', warn: cssVar('--warn') || '#ef6b5b',
};
const INK_RGB = '231,226,214';
const FONT = '"Atkinson Hyperlegible Next", system-ui, sans-serif';

const st = {
  lang: 'de', running: true, inView: true, pageVisible: !document.hidden, inFlight: false, booted: false,
  last: null, hist: [], histScope: null, turnNo: undefined, turnMark: false, resetMark: false, resetNoteUntil: 0, reveal: false,
  pendingFocus: null, tips: [], tipsKey: '', mode: 'imaging', stamps: [],
  frameVisible: true, lupeVisible: true, wfPending: null,
};
const reduceMQ = window.matchMedia('(prefers-reduced-motion: reduce)');
const phoneMQ = window.matchMedia('(max-width: 759px)');
const ss = { get(k) { try { return sessionStorage.getItem(k); } catch (e) { return null; } }, set(k, v) { try { sessionStorage.setItem(k, v); } catch (e) { /* private mode */ } } };
let send = null;

// floating mini view; its elements are kept as references because they may move into a PiP window
const mini = { el: $('mini'), closed: ss.get('cn-mini-closed') === '1', collapsed: ss.get('cn-mini-fold') ? ss.get('cn-mini-fold') === '1' : phoneMQ.matches, pip: null, shown: false };
const M = {
  frame: $('miniFrame'), donut: $('miniDonut'), stab: $('miniStab'), phase: $('miniPhase'), vals: $('miniC').parentElement,
  c: $('miniC'), t: $('miniT'), screws: $('miniScrews'), fold: $('miniFold'), close: $('miniClose'), pipBtn: $('miniPip'), jump: $('miniJump'),
};

// ---------- language ----------
function t(key, vars) {
  let s = STRINGS[st.lang]?.[key];
  if (s === undefined) s = STRINGS.de[key] ?? key;
  return vars ? s.replace(/\{(\w+)\}/g, (_, k) => (vars[k] ?? '')) : s;
}
const dec = (s) => (st.lang === 'de' ? s.replace('.', ',') : s);
function num(v, d) {
  const s = Math.abs(v).toFixed(d);
  return (v < 0 && Number(s) !== 0 ? '−' : '') + dec(s);
}
function signed(v, d) {
  const s = Math.abs(v).toFixed(d);
  return (Number(s) === 0 ? '±' : v > 0 ? '+' : '−') + dec(s);
}
const len = (v) => Math.hypot(v[0], v[1]);
const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]);

// Language precedence: ?lang= in the URL, then the visitor's earlier explicit choice, then the browser
// (first entry of navigator.languages: de* -> German, anything else -> English).
// The inline script in index.html applies the same rule to <html lang> before the first paint.
function initialLang() {
  try { const q = new URLSearchParams(location.search).get('lang'); if (q && STRINGS[q]) return q; } catch (e) { /* no URL API */ }
  try { const s = localStorage.getItem('cn-lang'); if (s && STRINGS[s]) return s; } catch (e) { /* storage unavailable */ }
  const nav = String((navigator.languages && navigator.languages[0]) || navigator.language || '').toLowerCase();
  return nav.startsWith('de') ? 'de' : 'en';
}
// persist = true only for a click on the DE/EN switch, so a first visit never freezes the default
function applyLang(lang, persist = false) {
  st.lang = STRINGS[lang] ? lang : 'en';
  root.lang = st.lang;
  document.title = t('pageTitle');
  document.querySelector('meta[name="description"]')?.setAttribute('content', t('metaDesc'));
  applyStatic(document);
  if (mini.pip) { applyStatic(mini.el); mini.pip.document.documentElement.lang = st.lang; }
  document.querySelectorAll('[data-lang]').forEach((b) => b.setAttribute('aria-pressed', String(b.dataset.lang === st.lang)));
  if (persist) { try { localStorage.setItem('cn-lang', st.lang); } catch (e) { /* private mode */ } }
  buildManual(); buildDiagrams(); buildBarTables(); updateBf(); updateRunState();
  st.tipsKey = '';
  $('phText').dataset.html = '';
  miniLabels();
  setCfg({ lang: st.lang });
  paint();
}
function applyStatic(node) {
  node.querySelectorAll('[data-i18n]').forEach((el) => { el.textContent = t(el.dataset.i18n); });
  node.querySelectorAll('[data-i18n-html]').forEach((el) => { el.innerHTML = t(el.dataset.i18nHtml); });
  node.querySelectorAll('[data-i18n-aria]').forEach((el) => el.setAttribute('aria-label', t(el.dataset.i18nAria)));
  node.querySelectorAll('[data-i18n-attr]').forEach((el) => {
    for (const pair of el.dataset.i18nAttr.split(';')) { const [a, k] = pair.split(':'); el.setAttribute(a, t(k)); }
  });
}

// ---------- engine connection (module worker, main-thread fallback) ----------
let fellBack = false;
function boot() {
  let w;
  try { w = new Worker(new URL('./worker.js', import.meta.url), { type: 'module' }); }
  catch (e) { fallback(true); return; }
  w.onmessage = (e) => onMsg(e.data);
  w.onerror = (e) => { if (e.preventDefault) e.preventDefault(); w.terminate(); fallback(true); };
  send = (m) => w.postMessage(m);
  send({ type: 'init', opts: { mode: st.mode } });
}
async function fallback(note) {
  if (fellBack) return;
  fellBack = true; st.inFlight = false;
  if (note) showErr(t('errWorker'));
  try {
    const { SimEngine } = await import('./engine.js');
    const eng = new SimEngine({ mode: st.mode });
    send = (m) => setTimeout(() => {
      try {
        if (m.type === 'set') eng.set(m.cfg);
        if (m.type === 'screw') eng.turnScrew(m.mirror, m.idx, m.deg);
        if (m.type === 'apply') eng.applyAdvice(m.err ?? 0.2);
        if (m.type === 'step') onMsg({ type: 'frame', r: eng.step() });
      } catch (err) { onMsg({ type: 'error', msg: String(err && err.stack || err) }); }
    }, m.type === 'step' ? 40 : 0);
    onMsg({ type: 'ready' });
  } catch (err) { showErr(t('errEngine', { m: String(err && err.message || err) })); }
}
function showErr(text) { const e = $('err'); e.textContent = text; e.hidden = false; }

function onMsg(m) {
  if (m.type === 'ready') { st.booted = true; syncControls(); requestStep(); return; }
  if (m.type === 'error') {
    st.inFlight = false; st.running = false; updateRunState();
    showErr(t('errEngine', { m: m.msg.split('\n')[0] }));
    return;
  }
  if (m.type === 'frame') {
    st.inFlight = false;
    ingest(m.r);
    paint();
    setTimeout(requestStep, 60);
  }
}
function requestStep() {
  updateRunState();
  if (!send || !st.booted || st.inFlight) return;
  if (!st.running || !simVisible()) return;
  st.inFlight = true;
  updateRunState();
  send({ type: 'step' });
}
const simVisible = () => !!mini.pip || (st.inView && st.pageVisible);
function updateRunState() {
  const busy = st.inFlight;
  $('frame').classList.toggle('busy', busy);
  $('runState').textContent = !st.running ? t('paused') : !simVisible() && !busy ? t('held') : t('busy');
  $('run').setAttribute('aria-pressed', String(!st.running));
  $('runLabel').textContent = st.running ? t('pause') : t('resume');
}
const setCfg = (cfg) => send && send({ type: 'set', cfg });
// browsers may restore form state on reload: hand the visible settings to the fresh engine
function syncControls() {
  st.reveal = $('reveal').checked;
  $('tool').classList.toggle('reveal', st.reveal);
  st.mode = $('mode').value;
  const scopeKey = document.querySelector('input[name="scope"]:checked')?.value ?? 'f375';
  const workflow = document.querySelector('input[name="wf"]:checked')?.value ?? 'auto';
  setCfg({
    scopeKey, seeing: $('seeing').value, exp: +$('exp').value, cc: $('cc').checked, backfocus: +$('bf').value, mode: st.mode, workflow, lang: st.lang,
    primaryScrewAngle: clampAng($('angPNum').value), secondaryScrewAngle: clampAng($('angSNum').value),
  });
  updateBf();
}

// ---------- incoming frame ----------
const off = document.createElement('canvas');
function ingest(r) {
  st.last = r;
  $('boot').hidden = true;
  if (st.histScope !== r.settings.scopeKey) { st.hist = []; st.histScope = r.settings.scopeKey; }
  if (r.turnNo !== st.turnNo) { if (st.turnNo !== undefined) st.turnMark = true; st.turnNo = r.turnNo; }
  if (st.pendingFocus !== null && Math.abs(r.settings.focus - st.pendingFocus) < 1e-6) st.pendingFocus = null;
  if (r.stability?.reset) {
    st.resetMark = true;
    st.resetNoteUntil = performance.now() + 6000;
    setTimeout(() => { paintStability(st.last); paintMini(); }, 6100);
  }
  const ms = r.meas;
  if (ms || st.turnMark || st.resetMark) {
    st.hist.push({ c: ms ? len(ms.C) : null, t: ms ? len(ms.T) * 1e3 : null, tc: len(r.truth.C), tt: len(r.truth.T) * 1e3, turn: st.turnMark, reset: st.resetMark });
    st.turnMark = false; st.resetMark = false;
    if (st.hist.length > 160) st.hist.shift();
  }
  // preview image into an offscreen canvas
  const p = r.preview;
  if (off.width !== p.w || off.height !== p.h) { off.width = p.w; off.height = p.h; }
  const oc = off.getContext('2d'), id = oc.createImageData(p.w, p.h);
  for (let i = 0; i < p.w * p.h; i++) { const v = p.data[i]; id.data[4 * i] = v; id.data[4 * i + 1] = v; id.data[4 * i + 2] = v; id.data[4 * i + 3] = 255; }
  oc.putImageData(id, 0, 0);
  // magnifier stamps
  st.stamps = r.stamps.map((s) => {
    const c = document.createElement('canvas'); c.width = s.S; c.height = s.S;
    const g = c.getContext('2d'), im = g.createImageData(s.S, s.S);
    for (let k = 0; k < s.S * s.S; k++) { const v = s.data[k]; im.data[4 * k] = v; im.data[4 * k + 1] = v; im.data[4 * k + 2] = v; im.data[4 * k + 3] = 255; }
    g.putImageData(im, 0, 0);
    return { ...s, canvas: c };
  });
  buildSheets(r);
}

// ---------- live short exposures: the donuts dance and boil ----------
// r.live = { S, dtMs, stamps: [{ key, frames: Uint8ClampedArray[] }] }; optional (absent near focus)
const anim = { sheets: new Map(), dt: 100, t0: 0, raf: 0, rafWin: null, last: -1 };
function buildSheets(r) {
  anim.sheets = new Map();
  const L = r.live;
  if (L && L.S > 0 && Array.isArray(L.stamps)) {
    for (const ls of L.stamps) {
      const fr = (ls.frames || []).filter((f) => f && f.length >= L.S * L.S);
      if (!fr.length) continue;
      const c = document.createElement('canvas'); c.width = L.S * fr.length; c.height = L.S;
      const g = c.getContext('2d'), im = g.createImageData(L.S, L.S);
      fr.forEach((f, i) => {
        for (let k = 0; k < L.S * L.S; k++) { const v = f[k]; im.data[4 * k] = v; im.data[4 * k + 1] = v; im.data[4 * k + 2] = v; im.data[4 * k + 3] = 255; }
        g.putImageData(im, i * L.S, 0);
      });
      anim.sheets.set(ls.key, { canvas: c, n: fr.length, S: L.S });
    }
    anim.dt = Math.max(30, +L.dtMs || 100);
  }
  anim.t0 = performance.now(); anim.last = -1;
}
const animating = () => anim.sheets.size > 0 && st.running && !reduceMQ.matches;
function tick(now) {
  anim.raf = 0;
  if (!animating()) { drawStamps(null); drawMiniDonut(null); return; }
  const idx = Math.floor((now - anim.t0) / anim.dt);
  if (idx !== anim.last) { anim.last = idx; if (st.lupeVisible) drawStamps(idx); drawMiniDonut(idx); }
  anim.rafWin = mini.pip || window;
  anim.raf = anim.rafWin.requestAnimationFrame(tick);
}
function kick() {
  if (anim.raf) { anim.rafWin.cancelAnimationFrame(anim.raf); anim.raf = 0; }
  anim.last = -1;
  anim.rafWin = mini.pip || window;
  anim.raf = anim.rafWin.requestAnimationFrame(tick);
}
// draw one magnifier stamp: a live short exposure (idx) or the 2 s frame (idx = null)
function drawStamp(c, s, idx) {
  const g = c.getContext('2d'), W = c.width;
  const sheet = idx !== null && idx !== undefined ? anim.sheets.get(s.name) : null;
  g.imageSmoothingEnabled = false;
  if (sheet) g.drawImage(sheet.canvas, (idx % sheet.n) * sheet.S, 0, sheet.S, sheet.S, 0, 0, W, W);
  else g.drawImage(s.canvas, 0, 0, W, W);
  // fitted rim and hole of the 2 s frame; dimmed while the short exposures play
  // (the live frames cover the same field as the 2 s stamp, at r.live.zoom x its resolution)
  const z = W / s.S;
  const X = (v) => W / 2 + (v - s.S / 2) * z;
  g.globalAlpha = sheet ? 0.45 : 1; g.lineWidth = sheet ? 1.5 : 2;
  g.strokeStyle = COL.prim; g.beginPath(); g.arc(X(s.ox), X(s.oy), s.R * z, 0, 2 * Math.PI); g.stroke();
  g.strokeStyle = COL.sec; g.beginPath(); g.arc(X(s.ix), X(s.iy), s.r * z, 0, 2 * Math.PI); g.stroke();
  g.globalAlpha = 1;
}
function drawStamps(idx) {
  const box = $('lupe');
  // backing store at display resolution: the live frames have 3x the pixels of the 2 s stamp
  st.stamps.forEach((s, i) => { const c = box.children[i]?.querySelector('canvas'); if (c) { fitCanvas(c); drawStamp(c, s, idx); } });
}

// ---------- paint everything from st.last ----------
function paint() {
  drawLive(); drawRail(); drawHist(); paintLupe();
  const r = st.last;
  if (!r) { paintPlates(null); updateMini(); return; }
  paintStability(r);
  paintWorkflow(r);
  $('cFrame').textContent = r.frameNo;
  $('cDonuts').textContent = r.nDonuts;
  $('cPairs').textContent = t('windowVal', { n: r.pairs });
  $('camInfo').textContent = t('camInfo', { bin: r.settings.bin });
  paintReadouts(r);
  paintTips(r);
  paintFocuser(r);
  paintPlates(r);
  syncAngles(r);
  paintTruth(r);
  updateMini();
  paintMini();
  kick();
}

// ---------- stability: frames taken while the telescope still shakes are discarded ----------
function stabInfo(r) {
  const s = r?.stability;
  if (!s) return null;
  if (s.state === 'disturbed') {
    const detail = s.reason === 'shift' ? (s.shiftArcsec == null ? t('stLost') : t('stShift', { a: num(s.shiftArcsec, 1) })) : s.reason === 'smear' ? t('stSmear') : '';
    return { cls: 'warn', icon: ICON.warn, text: t('stDisturbed'), detail };
  }
  if (s.state === 'settling') return { cls: 'info', icon: ICON.info, text: t('stSettling', { n: s.settled ?? 0, m: s.needed ?? 0 }), detail: '' };
  return { cls: 'ok', icon: ICON.ok, text: t('stStable'), detail: '' };
}
function setBadge(el, info, withDetail) {
  if (!info) { el.hidden = true; return; }
  const html = `${info.icon}<span>${esc(info.text)}${withDetail && info.detail ? `<small>${esc(info.detail)}</small>` : ''}</span>`;
  if (el.dataset.html !== html) { el.innerHTML = html; el.dataset.html = html; }
  el.className = 'badge ' + info.cls;
  el.title = info.detail || '';
  el.hidden = false;
}
function paintStability(r) {
  const info = stabInfo(r);
  $('tool').classList.toggle('has-stab', !!info);
  $('frameState').hidden = !info;
  setBadge($('stab'), info, true);
  const note = performance.now() < st.resetNoteUntil;
  const rn = $('stabReset');
  if (note) setBadge(rn, { cls: 'warn', icon: ICON.warn, text: t('stReset'), detail: '' }, false); else rn.hidden = true;
}

// ---------- workflow: automatic (measure, then adjust) or manual focuser ----------
function phaseText(wf, r, short) {
  if (!wf) return '';
  if (wf.mode !== 'auto') return short ? t('phManual') : `<b>${esc(t('phManual'))}</b> <span>${esc(t('phManualSub'))}</span>`;
  if (wf.failure) return short ? t('phFailed') : `<b>${esc(t('phFailed'))}</b> <span>${esc(t(wf.failure === 'shake' ? 'phFailShake' : 'phFailDonuts'))}</span>`;
  if (wf.phase === 'measure') {
    const p = wf.progress || { done: 0, total: 0 };
    const head = t('phMeasure', { d: p.done ?? 0, n: p.total ?? 0 });
    return short ? head : `<b>${esc(head)}</b> <span>${esc(t('phMeasureSub'))}</span>`;
  }
  if (wf.phase === 'adjust') {
    // calm for a few frames: the other focus side is taken in again (secondary tilt)
    const sub = wf.refining ? t('phRefineSub') : t('phAdjustSub', { v: signed((wf.home ?? 1) * (wf.distance ?? Math.abs(r.settings.focus)), 2) + ' mm' });
    return short ? t('phAdjust') : `<b>${esc(t('phAdjust'))}</b> <span>${esc(sub)}</span>`;
  }
  return '';
}
function lockFocuser(on) {
  document.querySelectorAll('[data-fm], #fFlip, #fZero').forEach((b) => { b.disabled = on; });
  $('fAutoHint').hidden = !on;
}
function paintWorkflow(r) {
  const wf = r.workflow;
  $('workflow').hidden = !wf;
  if (!wf) { lockFocuser(false); $('restart').hidden = false; return; }
  if (st.wfPending && wf.mode === st.wfPending) st.wfPending = null;
  const mode = st.wfPending || wf.mode;
  const radio = document.querySelector(`input[name="wf"][value="${mode}"]`);
  if (radio && !radio.checked) radio.checked = true;
  const auto = mode === 'auto';
  $('phases').hidden = !auto;
  const p = wf.progress, frac = p && p.total ? Math.min(1, (p.done ?? 0) / p.total) : 0;
  const measuring = auto && wf.phase === 'measure', adjusting = auto && wf.phase === 'adjust';
  $('ph1').toggleAttribute('aria-current', false); $('ph2').toggleAttribute('aria-current', false);
  if (measuring) $('ph1').setAttribute('aria-current', 'step');
  if (adjusting) $('ph2').setAttribute('aria-current', 'step');
  $('ph1').classList.toggle('done', adjusting);
  $('ph1Fill').style.width = (adjusting ? 100 : measuring ? frac * 100 : 0) + '%';
  $('ph2Fill').style.width = adjusting ? '100%' : '0%';
  $('ph1Bar').setAttribute('aria-valuenow', String(adjusting ? 1 : frac));
  const txt = phaseText({ ...wf, mode }, r, false) + (wf.calibrated && auto ? ` <span class="cal">${ICON.ok}${esc(t('phCalibrated'))}</span>` : '');
  if ($('phText').dataset.html !== txt) { $('phText').innerHTML = txt; $('phText').dataset.html = txt; }
  $('remeasure').hidden = !auto;
  $('restart').hidden = auto;
  lockFocuser(auto);
}

function paintReadouts(r) {
  const ms = r.meas, tol = r.tol;
  const gauge = (el, v, tl) => { el.style.width = (v == null ? 0 : Math.min(1, v / (3 * tl)) * 100) + '%'; };
  const tolNote = (v, tl, txt) => {
    if (v == null) return `<span>${esc(t('tolerance', { v: txt }))}</span>`;
    return v <= tl
      ? `${ICON.ok}<span>${esc(t('inTol', { v: txt }))}</span>`
      : `<span>${esc(t('overTol', { x: num(v / tl, 1), v: txt }))}</span>`;
  };
  const c = ms ? len(ms.C) : null, tt = ms ? len(ms.T) * 1e3 : null;
  $('vC').innerHTML = c == null ? esc(t('measuring')) : `${num(c, 2)}<small>mm</small>`;
  $('vT').innerHTML = tt == null ? esc(t('measuring')) : `${num(tt, 2)}<small>mrad</small>`;
  $('vC').classList.toggle('wait', c == null); $('vT').classList.toggle('wait', tt == null);
  gauge($('gC'), c, tol.C); gauge($('gT'), tt, tol.T * 1e3);
  $('nC').innerHTML = tolNote(c, tol.C, num(tol.C, 2) + ' mm');
  $('nT').innerHTML = tolNote(tt, tol.T * 1e3, num(tol.T * 1e3, 2) + ' mrad');
  if (!r.settings.cc) { $('vB').textContent = '–'; $('nB').textContent = t('noCC'); }
  else if (ms && ms.ccComa !== null && ms.ccComa !== undefined) {
    const pc = ms.ccComa * 100, zero = Math.abs(pc) < Math.max(1, 2 * (ms.ccComaErr ?? 0) * 100);
    $('vB').innerHTML = zero ? '≈ 0<small>%</small>' : `${signed(pc, 0)}<small>%</small>`;
    $('nB').textContent = zero ? t('ccFine') : pc > 0 ? t('under') : t('over');
  } else { $('vB').textContent = '–'; $('nB').textContent = t('ccNote'); }
  $('vF').innerHTML = ms ? `${signed(ms.cornerDefocus * 1e3, 0)}<small>µm</small>` : '–';
}

const ICON = {
  ok: '<svg class="ico" viewBox="0 0 20 20" width="18" height="18" aria-hidden="true"><circle cx="10" cy="10" r="8.2" fill="none" stroke="currentColor" stroke-width="1.6"/><path d="M6.2 10.3 8.9 13l5-5.6" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>',
  info: '<svg class="ico" viewBox="0 0 20 20" width="18" height="18" aria-hidden="true"><circle cx="10" cy="10" r="8.2" fill="none" stroke="currentColor" stroke-width="1.6"/><path d="M10 9v5" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/><circle cx="10" cy="6.3" r="1.1" fill="currentColor"/></svg>',
  warn: '<svg class="ico" viewBox="0 0 20 20" width="18" height="18" aria-hidden="true"><path d="M10 2.4 18.2 17H1.8Z" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linejoin="round"/><path d="M10 7.8v4.4" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/><circle cx="10" cy="14.6" r="1.05" fill="currentColor"/></svg>',
};

function paintTips(r) {
  const tips = r.tips || [];
  const auto = r.workflow?.mode === 'auto';
  const key = st.lang + auto + JSON.stringify(tips);
  if (key === st.tipsKey) return;
  st.tipsKey = key; st.tips = tips;
  const ul = $('tips');
  const focused = document.activeElement && ul.contains(document.activeElement) ? document.activeElement.dataset.tip : null;
  // tips with an id come localized from the engine; older engines send German text only
  const localized = tips.length > 0 && tips.every((x) => x.id);
  $('assistNote').hidden = localized;
  if (!tips.length) { ul.innerHTML = `<li class="tip-empty">${esc(t('tipsWaiting'))}</li>`; return; }
  ul.innerHTML = tips.map((tip, i) => {
    const a = tip.action;
    const actionable = a && (a.defocusMM || a.expFactor || a.exp || (a.flip && !auto));
    const label = a && a.flip ? t('otherSide') : t('apply');
    const area = STRINGS[st.lang]['area_' + tip.area] ?? tip.area;
    const lvl = STRINGS[st.lang]['lvl_' + tip.level] ?? '';
    return `<li class="${esc(tip.level)}">${ICON[tip.level] || ICON.info}<span><span class="vh">${esc(lvl)}: </span><span class="area">${esc(area)}</span><span lang="${localized ? st.lang : 'de'}">${esc(tip.text)}</span></span>${actionable ? `<button type="button" class="btn act" data-tip="${i}">${esc(label)}</button>` : ''}</li>`;
  }).join('');
  if (focused !== null && focused !== undefined) ul.querySelector(`[data-tip="${focused}"]`)?.focus();
}

function paintFocuser(r) {
  const f = r.settings.focus;
  const pos = signed(f, 2) + ' mm';
  if ($('fPos').textContent !== pos) $('fPos').textContent = pos; // live region: announce changes only
  $('fSide').textContent = st.pendingFocus !== null ? t('focMoving', { v: signed(st.pendingFocus, 2) + ' mm' })
    : Math.abs(f) < 0.3 ? t('focAt') : f > 0 ? t('focExtra') : t('focIntra');
  const fm = r.meas?.focusMeasured;
  $('fMeas').textContent = fm != null && Math.abs(f) >= 0.3 ? t('focFromSize', { v: signed(fm, 2) + ' mm' }) : '';
  const plan = Math.abs(f) < 0.3 && !r.measMode ? 'plan_focus' : r.measMode ? 'plan_' + r.measMode : 'plan_none';
  $('fMode').textContent = t(plan);
}

// focuser rail: position between -4 and +4 mm, recommended band 15-30 px donut radius
function drawRail() {
  const svg = $('rail'), W = Math.max(200, svg.clientWidth || 300), H = 60;
  svg.setAttribute('viewBox', `0 0 ${W} ${H}`);
  const r = st.last, lim = 4, pad = 10;
  const X = (v) => pad + (Math.max(-lim, Math.min(lim, v)) + lim) / (2 * lim) * (W - 2 * pad);
  const y = 36;
  let s = '';
  if (r) {
    const N = r.settings.N, pix = r.preview.pixMM;
    const lo = 2 * N * 15 * pix, hi = 2 * N * 30 * pix;
    for (const sg of [-1, 1]) {
      const a = X(sg * lo), b = X(sg * hi);
      s += `<rect x="${Math.min(a, b).toFixed(1)}" y="${y - 7}" width="${Math.abs(b - a).toFixed(1)}" height="14" rx="2" style="fill:rgba(${INK_RGB},.09)"/>`;
    }
    s += `<text x="${X((lo + hi) / 2).toFixed(1)}" y="11" text-anchor="middle" style="fill:${COL.mute};font:12px ${FONT}">${esc(t('railBand'))}</text>`;
  }
  s += `<line x1="${pad}" x2="${W - pad}" y1="${y}" y2="${y}" style="stroke:${COL.mute};stroke-width:1"/>`;
  for (let m = -lim; m <= lim; m++) {
    const L = m === 0 ? 9 : 4;
    s += `<line x1="${X(m).toFixed(1)}" x2="${X(m).toFixed(1)}" y1="${y - L}" y2="${y + L}" style="stroke:${m === 0 ? COL.ink : COL.mute};stroke-width:${m === 0 ? 1.5 : 1}"/>`;
  }
  const lab = (x, txt, anchor) => `<text x="${x}" y="${H - 2}" text-anchor="${anchor}" style="fill:${COL.mute};font:12px ${FONT}">${esc(txt)}</text>`;
  s += lab(pad, '← ' + t('railIn'), 'start') + lab(X(0), t('railFocus'), 'middle') + lab(W - pad, t('railOut') + ' →', 'end');
  if (r) {
    const fm = r.meas?.focusMeasured;
    if (fm != null && Math.abs(r.settings.focus) >= 0.3) s += `<circle cx="${X(fm).toFixed(1)}" cy="${y}" r="4" style="fill:none;stroke:${COL.ink2};stroke-width:1.4"/>`;
    if (st.pendingFocus !== null) {
      const px = X(st.pendingFocus);
      s += `<path d="M${(px - 6).toFixed(1)} ${y - 16}h12l-6 9z" style="fill:none;stroke:${COL.ink};stroke-width:1.4;stroke-linejoin:round"/>`;
    }
    const fx = X(r.settings.focus);
    s += `<path d="M${(fx - 7).toFixed(1)} ${y - 17}h14l-7 10z" style="fill:${COL.ink}"/><line x1="${fx.toFixed(1)}" x2="${fx.toFixed(1)}" y1="${y - 7}" y2="${y + 7}" style="stroke:${COL.ink};stroke-width:2"/>`;
  }
  svg.innerHTML = s;
}

// ---------- live frame ----------
const cv = $('live'), ctx = cv.getContext('2d');
function drawLive() {
  const dpr = window.devicePixelRatio || 1, Wc = cv.clientWidth, Hc = cv.clientHeight;
  if (!Wc || !Hc) return;
  const bw = Math.round(Wc * dpr), bh = Math.round(Hc * dpr);
  if (cv.width !== bw || cv.height !== bh) { cv.width = bw; cv.height = bh; }
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.fillStyle = COL.well; ctx.fillRect(0, 0, Wc, Hc);
  const r = st.last; if (!r) return;
  const p = r.preview;
  const k = Math.min(Wc / p.w, Hc / p.h), ox = (Wc - p.w * k) / 2, oy = (Hc - p.h * k) / 2;
  ctx.imageSmoothingEnabled = true;
  ctx.drawImage(off, ox, oy, p.w * k, p.h * k);
  const P = (x, y) => [ox + x * k, oy + y * k];
  const Q = (q) => P((p.W / 2 + q[0] / p.pixMM) / p.scale, (p.H / 2 - q[1] / p.pixMM) / p.scale);
  const pxPerMM = k / p.scale / p.pixMM;
  const [cx, cy] = P(p.w / 2, p.h / 2);
  const iw = p.w * k, ih = p.h * k;

  // engraved sensor ruler, 1 mm ticks
  ctx.strokeStyle = `rgba(${INK_RGB},.42)`; ctx.lineWidth = 1; ctx.beginPath();
  const nX = Math.floor(iw / 2 / pxPerMM), nY = Math.floor(ih / 2 / pxPerMM);
  for (let m = -nX; m <= nX; m++) {
    const x = Math.round(cx + m * pxPerMM) + 0.5, L = m === 0 ? 12 : m % 5 === 0 ? 8 : 4;
    ctx.moveTo(x, oy); ctx.lineTo(x, oy + L); ctx.moveTo(x, oy + ih); ctx.lineTo(x, oy + ih - L);
  }
  for (let m = -nY; m <= nY; m++) {
    const y = Math.round(cy - m * pxPerMM) + 0.5, L = m === 0 ? 12 : m % 5 === 0 ? 8 : 4;
    ctx.moveTo(ox, y); ctx.lineTo(ox + L, y); ctx.moveTo(ox + iw, y); ctx.lineTo(ox + iw - L, y);
  }
  ctx.stroke();

  // donut fits and hole offsets (x6)
  for (const d of r.donuts) {
    const [x, y] = P(d.x, d.y);
    ctx.strokeStyle = `rgba(${INK_RGB},.22)`; ctx.lineWidth = 1;
    ctx.beginPath(); ctx.arc(x, y, d.R * k, 0, 2 * Math.PI); ctx.stroke();
    const [hx, hy] = P(d.x + 6 * (d.ix - d.x), d.y + 6 * (d.iy - d.y));
    ctx.strokeStyle = `rgba(${INK_RGB},.85)`; ctx.lineWidth = 1.3;
    ctx.beginPath(); ctx.moveTo(x, y); ctx.lineTo(hx, hy); ctx.stroke();
  }
  // sensor centre
  ctx.strokeStyle = `rgba(${INK_RGB},.85)`; ctx.lineWidth = 1;
  ctx.beginPath(); ctx.moveTo(cx - 12, cy + .5); ctx.lineTo(cx + 12, cy + .5); ctx.moveTo(cx + .5, cy - 12); ctx.lineTo(cx + .5, cy + 12); ctx.stroke();
  // tolerance circle for C
  ctx.setLineDash([3, 3]); ctx.strokeStyle = COL.prim; ctx.lineWidth = 1.2;
  ctx.beginPath(); ctx.arc(cx, cy, Math.max(3, r.tol.C * pxPerMM), 0, 2 * Math.PI); ctx.stroke(); ctx.setLineDash([]);

  const ell = (q, e, col) => {
    const [x, y] = Q(q);
    ctx.globalAlpha = .28; ctx.fillStyle = col; ctx.beginPath();
    ctx.ellipse(x, y, Math.max(3, e[0] * pxPerMM), Math.max(3, e[1] * pxPerMM), 0, 0, 2 * Math.PI); ctx.fill(); ctx.globalAlpha = 1;
  };
  const diamond = (q, col, dashed) => {
    const [x, y] = Q(q);
    ctx.setLineDash(dashed ? [3, 2] : []); ctx.strokeStyle = col; ctx.lineWidth = 1.8;
    ctx.beginPath(); ctx.moveTo(x, y - 7); ctx.lineTo(x + 7, y); ctx.lineTo(x, y + 7); ctx.lineTo(x - 7, y); ctx.closePath(); ctx.stroke(); ctx.setLineDash([]);
  };
  const dot = (q, col, dashed) => {
    const [x, y] = Q(q);
    if (dashed) { ctx.setLineDash([3, 2]); ctx.strokeStyle = col; ctx.lineWidth = 1.6; ctx.beginPath(); ctx.arc(x, y, 6, 0, 2 * Math.PI); ctx.stroke(); ctx.setLineDash([]); return; }
    ctx.fillStyle = COL.well; ctx.beginPath(); ctx.arc(x, y, 6.5, 0, 2 * Math.PI); ctx.fill();
    ctx.fillStyle = col; ctx.beginPath(); ctx.arc(x, y, 4.5, 0, 2 * Math.PI); ctx.fill();
  };
  // shadow reference ring and H
  { const [x, y] = Q(r.hRef); ctx.strokeStyle = COL.cam; ctx.lineWidth = 1.4; ctx.beginPath(); ctx.arc(x, y, 9, 0, 2 * Math.PI); ctx.stroke(); }
  const ms = r.meas;
  if (ms) {
    if (ms.H) { if (ms.eH) ell(ms.H, ms.eH, COL.cam); diamond(ms.H, COL.cam, false); }
    // focal-plane tilt arrow (direction in which best focus moves outwards)
    const T = ms.T, lt = len(T);
    if (lt > 1e-7) {
      const L = Math.min(Wc, Hc) * 0.2 * Math.min(1, lt / 2e-3) / lt;
      const ax = cx + T[0] * L, ay = cy - T[1] * L, an = Math.atan2(ay - cy, ax - cx);
      ctx.strokeStyle = COL.sec; ctx.lineWidth = 3; ctx.lineCap = 'round';
      ctx.beginPath(); ctx.moveTo(cx, cy); ctx.lineTo(ax - 6 * Math.cos(an), ay - 6 * Math.sin(an)); ctx.stroke(); ctx.lineCap = 'butt';
      ctx.fillStyle = COL.sec; ctx.beginPath(); ctx.moveTo(ax + 3 * Math.cos(an), ay + 3 * Math.sin(an));
      ctx.lineTo(ax - 11 * Math.cos(an - .45), ay - 11 * Math.sin(an - .45)); ctx.lineTo(ax - 11 * Math.cos(an + .45), ay - 11 * Math.sin(an + .45)); ctx.closePath(); ctx.fill();
    }
    ell(ms.C, ms.eC, COL.prim);
    const [qx, qy] = Q(ms.C);
    ctx.strokeStyle = COL.prim; ctx.lineWidth = 1.5; ctx.beginPath(); ctx.moveTo(cx, cy); ctx.lineTo(qx, qy); ctx.stroke();
    dot(ms.C, COL.prim, false);
  }
  if (st.reveal) { dot(r.truth.C, COL.prim, true); diamond(r.truth.H, COL.cam, true); }
  drawInset(r, Wc, Hc);
}

// magnified view of the sensor centre: C, its uncertainty and the tolerance circle at a readable scale
function drawInset(r, Wc, Hc) {
  const S = Math.round(Math.max(92, Math.min(156, Math.min(Wc, Hc) * 0.34)));
  const x0 = 10, y0 = Hc - S - 10, head = 18;
  const ms = r.meas, tol = r.tol.C;
  const need = Math.max(2.5 * tol, ms ? len(ms.C) * 1.3 : 0, st.reveal ? len(r.truth.C) * 1.3 : 0);
  const steps = [0.25, 0.5, 0.75, 1, 1.5, 2, 3, 4, 5, 8];
  const Rf = steps.find((v) => v >= need) ?? 8;
  const pcx = x0 + S / 2, pcy = y0 + head + (S - head) / 2, rad = (S - head) / 2 - 8, s = rad / Rf;
  ctx.fillStyle = 'rgba(5,7,11,.86)'; ctx.fillRect(x0, y0, S, S);
  ctx.strokeStyle = `rgba(${INK_RGB},.28)`; ctx.lineWidth = 1; ctx.strokeRect(x0 + .5, y0 + .5, S - 1, S - 1);
  ctx.fillStyle = COL.ink2; ctx.font = `12px ${FONT}`; ctx.textBaseline = 'top';
  ctx.fillText(t('insetLabel', { v: num(Rf, Rf < 1 ? 2 : 1) }), x0 + 7, y0 + 6);
  ctx.textBaseline = 'alphabetic';
  ctx.save(); ctx.beginPath(); ctx.rect(x0 + 1, y0 + head, S - 2, S - head - 1); ctx.clip();
  ctx.strokeStyle = `rgba(${INK_RGB},.35)`; ctx.beginPath();
  ctx.moveTo(pcx - rad, pcy + .5); ctx.lineTo(pcx + rad, pcy + .5); ctx.moveTo(pcx + .5, pcy - rad); ctx.lineTo(pcx + .5, pcy + rad); ctx.stroke();
  ctx.setLineDash([3, 3]); ctx.strokeStyle = COL.prim; ctx.lineWidth = 1.2;
  ctx.beginPath(); ctx.arc(pcx, pcy, tol * s, 0, 2 * Math.PI); ctx.stroke(); ctx.setLineDash([]);
  const at = (q) => [pcx + q[0] * s, pcy - q[1] * s];
  if (ms) {
    const [x, y] = at(ms.C);
    ctx.globalAlpha = .28; ctx.fillStyle = COL.prim; ctx.beginPath();
    ctx.ellipse(x, y, Math.max(2.5, ms.eC[0] * s), Math.max(2.5, ms.eC[1] * s), 0, 0, 2 * Math.PI); ctx.fill(); ctx.globalAlpha = 1;
    ctx.strokeStyle = COL.prim; ctx.lineWidth = 1.5; ctx.beginPath(); ctx.moveTo(pcx, pcy); ctx.lineTo(x, y); ctx.stroke();
    ctx.fillStyle = COL.well; ctx.beginPath(); ctx.arc(x, y, 6, 0, 2 * Math.PI); ctx.fill();
    ctx.fillStyle = COL.prim; ctx.beginPath(); ctx.arc(x, y, 4, 0, 2 * Math.PI); ctx.fill();
  }
  if (st.reveal) {
    const [x, y] = at(r.truth.C);
    ctx.setLineDash([3, 2]); ctx.strokeStyle = COL.prim; ctx.lineWidth = 1.5; ctx.beginPath(); ctx.arc(x, y, 6, 0, 2 * Math.PI); ctx.stroke(); ctx.setLineDash([]);
  }
  ctx.restore();
}

// ---------- magnifier ----------
const POS_GLYPH = (fx, fy) => `<svg viewBox="0 0 18 12" width="18" height="12" aria-hidden="true"><rect x=".75" y=".75" width="16.5" height="10.5" rx="1.5" style="fill:none;stroke:${COL.mute};stroke-width:1.2"/><circle cx="${(1.5 + fx * 15).toFixed(1)}" cy="${(1.5 + fy * 9).toFixed(1)}" r="1.9" style="fill:${COL.ink}"/></svg>`;
function paintLupe() {
  const box = $('lupe'), stamps = st.stamps;
  if (box.children.length !== stamps.length) {
    box.innerHTML = stamps.map(() => '<figure><canvas width="152" height="152" role="img"></canvas><figcaption></figcaption></figure>').join('');
  }
  stamps.forEach((s, i) => {
    const fig = box.children[i], c = fig.querySelector('canvas');
    const pos = t('pos_' + s.name);
    fig.querySelector('figcaption').innerHTML = `${POS_GLYPH(s.fx ?? .5, s.fy ?? .5)}<span>${esc(pos)}</span>`;
    c.setAttribute('aria-label', t('lupeAria', { pos }));
    drawStamp(c, s, animating() ? Math.max(0, anim.last) : null);
  });
}

// ---------- tilt plates and screw lists ----------
function plate(svg, tiltX, tiltY, screws, advice, col, flipY, label) {
  const cx = 150, cy = 100, R = 104, sq = 0.42;
  const mag = Math.hypot(tiltX, tiltY);
  const E = mag > 0 ? Math.min(44, 44 * mag / 1.5e-3) / (mag * R) : 0; // 1.5 mrad -> 44 px
  const pr = (x, y, z) => [cx + (flipY ? -y : y) * R, cy - x * R * sq - z];
  const Z = (x, y) => (tiltX * y - tiltY * x) * R * E;
  let ref = '', til = '';
  for (let i = 0; i <= 72; i++) {
    const a = 2 * Math.PI * i / 72, x = Math.cos(a), y = Math.sin(a);
    const [rx, ry] = pr(x, y, 0), [tx, ty] = pr(x, y, Z(x, y));
    ref += (i ? 'L' : 'M') + rx.toFixed(1) + ' ' + ry.toFixed(1);
    til += (i ? 'L' : 'M') + tx.toFixed(1) + ' ' + ty.toFixed(1);
  }
  let s = `<path d="${ref}" style="fill:none;stroke:${COL.mute};stroke-dasharray:4 4;stroke-width:1"/>`;
  s += `<path d="${til}" style="fill:${col};fill-opacity:.16;stroke:${col};stroke-width:2"/>`;
  if (screws) screws.angles.forEach((deg, i) => {
    const a = deg * Math.PI / 180, x = 0.82 * Math.cos(a), y = 0.82 * Math.sin(a);
    const [bx, by] = pr(x, y, 0), [tx, ty] = pr(x, y, Z(x, y));
    const adv = advice ? advice[i] : null;
    s += `<line x1="${bx.toFixed(1)}" y1="${by.toFixed(1)}" x2="${tx.toFixed(1)}" y2="${ty.toFixed(1)}" style="stroke:${COL.ink2};stroke-width:2"/>`;
    s += `<circle cx="${tx.toFixed(1)}" cy="${ty.toFixed(1)}" r="12" style="fill:${COL.night};stroke:${COL.ink2};stroke-width:1.5"/>`;
    s += `<text x="${tx.toFixed(1)}" y="${(ty + 5).toFixed(1)}" text-anchor="middle" style="fill:${COL.ink};font:600 15px 'Barlow Condensed',sans-serif">${esc(screws.labels[i])}</text>`;
    if (adv && Math.abs(adv.deg) > Math.max(adv.errDeg ?? 0, 0.5)) {
      const up = adv.deg > 0, ay2 = ty + (up ? -19 : 19), d = up ? 6 : -6;
      s += `<path d="M${tx + 18} ${ty} L${tx + 18} ${ay2} M${tx + 13} ${ay2 + d} L${tx + 18} ${ay2} L${tx + 23} ${ay2 + d}" style="fill:none;stroke:${col};stroke-width:2;stroke-linecap:round;stroke-linejoin:round"/>`;
    }
  });
  // focuser marker on the untilted reference rim: azimuth 0 points to the focuser (camera plate: its top)
  const [fx, fy] = pr(1, 0, 0);
  s += `<path d="M${(fx - 6).toFixed(1)} ${(fy - 12).toFixed(1)}h12l-6 10z" style="fill:${COL.ink};stroke:${COL.deck};stroke-width:1.5;stroke-linejoin:round"/>`;
  s += `<text x="${(fx - 13).toFixed(1)}" y="${(fy - 3).toFixed(1)}" text-anchor="end" style="fill:${COL.ink};font:500 13px ${FONT};paint-order:stroke;stroke:${COL.deck};stroke-width:4px;stroke-linejoin:round">${esc(label)}</text>`;
  svg.innerHTML = s;
}
const ROT = (cw) => `<svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true"><path d="${cw ? 'M12 4a8 8 0 1 1-8 8M1 15.5 4 12l3.5 3' : 'M12 4a8 8 0 1 0 8 8M16.5 15l3.5-3 3 3.5'}" style="fill:none;stroke:currentColor;stroke-width:2.2;stroke-linecap:round;stroke-linejoin:round"/></svg>`;
function fracTurn(deg) {
  const tr = Math.abs(deg) / 360; if (tr < 1 / 200) return '';
  const n = Math.round(1 / tr);
  return t('turnFrac', { f: n <= 1 ? num(tr, 1) : '1/' + n });
}
function screwList(el, adv, col, cwMeansUp) {
  if (!adv) { el.innerHTML = `<li class="wait">${esc(t('screwWait'))}</li>`; return; }
  el.innerHTML = adv.map((s) => {
    const quiet = Math.abs(s.deg) <= Math.max(s.errDeg ?? 0, 0.5);
    const cw = (s.deg > 0) === cwMeansUp;
    const v = Math.abs(s.deg) < 10 ? num(Math.abs(s.deg), 1) : String(Math.round(Math.abs(s.deg)));
    const err = num(s.errDeg ?? 0, 1);
    const fr = fracTurn(s.deg);
    const dir = cw ? t('right') : t('left');
    const sub = quiet ? `± ${err}°, ${t('noise')}` : `± ${err}°${fr ? ', ' + fr : ''}`;
    const aria = t('screwAria', { s: s.label, v: quiet ? '≈ 0°' : v + '°', dir: quiet ? t('noise') : `${dir} (${cw ? t('cw') : t('ccw')})` }) + `, ± ${err}°`;
    return `<li class="${quiet ? 'quiet' : ''}" aria-label="${esc(aria)}"><span class="knob" style="border-color:${quiet ? COL.mute : col}" aria-hidden="true">${esc(s.label)}</span><span class="rot" style="color:${col}" aria-hidden="true">${quiet ? '' : ROT(cw)}</span><span class="val" aria-hidden="true">${quiet ? '≈ 0°' : v + '°'}${quiet ? '' : `<span class="dir">${esc(dir)}</span>`}<span class="sub">${esc(sub)}</span></span></li>`;
  }).join('');
}
function paintPlates(r) {
  const est = r?.est, e = est?.est;
  const sc = r?.sc;
  const err2 = (a, b) => (est && est.err[a] !== undefined ? Math.hypot(est.err[a], est.err[b]) : 0);
  const meta = (tx, ty, ea, eb) => t('tiltErr', { v: num(Math.hypot(tx, ty) * 1e3, 2), e: num(err2(ea, eb) * 1e3, 2) });
  if (e) {
    plate($('pPlate'), e.pTiltX, e.pTiltY, sc.primaryScrews, r.advice?.primary, COL.prim, false, t('plateFocuser'));
    plate($('sPlate'), e.sTiltX, e.sTiltY, sc.secondaryScrews, r.advice?.secondary, COL.sec, true, t('plateFocuser'));
    $('pErr').textContent = meta(e.pTiltX, e.pTiltY, 'pTiltX', 'pTiltY');
    $('sErr').textContent = meta(e.sTiltX, e.sTiltY, 'sTiltX', 'sTiltY');
  } else {
    const ps = sc?.primaryScrews ?? { angles: [0, 120, 240], labels: ['A', 'B', 'C'] };
    const ss = sc?.secondaryScrews ?? { angles: [60, 180, 300], labels: ['1', '2', '3'] };
    plate($('pPlate'), 0, 0, ps, null, COL.prim, false, t('plateFocuser'));
    plate($('sPlate'), 0, 0, ss, null, COL.sec, true, t('plateFocuser'));
    $('pErr').textContent = t('measuring'); $('sErr').textContent = t('measuring');
  }
  const camOK = e && e.camTiltY !== undefined;
  if (camOK) {
    plate($('cPlate'), e.camTiltY, e.camTiltZ, null, null, COL.cam, false, t('plateTop'));
    $('cErr').textContent = meta(e.camTiltY, e.camTiltZ, 'camTiltY', 'camTiltZ');
  } else {
    plate($('cPlate'), 0, 0, null, null, COL.cam, false, t('plateTop'));
    $('cErr').textContent = t('camNotSep');
  }
  $('cText').textContent = camOK ? t('camTextFull') : t('camTextImaging');
  screwList($('pList'), r?.advice?.primary, COL.prim, true);
  screwList($('sList'), r?.advice?.secondary, COL.sec, false);
}

function paintTruth(r) {
  $('truth').hidden = !st.reveal;
  if (!st.reveal) return;
  const m = r.truth.mis;
  const rows = [
    ['truthC', num(len(r.truth.C), 2) + ' mm'],
    ['truthT', num(len(r.truth.T) * 1e3, 2) + ' mrad'],
    ['truthP', num(Math.hypot(m.pTiltX, m.pTiltY) * 1e3, 2) + ' mrad'],
    ['truthS', num(Math.hypot(m.sTiltX, m.sTiltY) * 1e3, 2) + ' mrad'],
    ['truthCam', num(Math.hypot(m.camTiltY ?? 0, m.camTiltZ ?? 0) * 1e3, 2) + ' mrad'],
  ];
  $('truthList').innerHTML = rows.map(([k, v]) => `<dt>${esc(t(k))}</dt><dd>${esc(v)}</dd>`).join('');
}

// ---------- history chart ----------
let histGeom = null;
function drawHist() {
  const svg = $('hist'), W = svg.clientWidth, H = svg.clientHeight;
  if (!W || !H) return;
  const h = st.hist, n = h.length;
  const m = { l: 44, r: 14, t: 24, b: 22 }, gap = 34;
  const pw = W - m.l - m.r, ph = (H - m.t - m.b - gap) / 2;
  const tol = st.last?.tol;
  const panels = [
    { key: 'c', tkey: 'tc', unit: 'mm', col: COL.prim, name: t('histC'), y0: m.t, tol: tol ? tol.C : null },
    { key: 't', tkey: 'tt', unit: 'mrad', col: COL.sec, name: t('histT'), y0: m.t + ph + gap, tol: tol ? tol.T * 1e3 : null },
  ];
  const X = (i) => m.l + (n > 1 ? i / (n - 1) : 0.5) * pw;
  let out = '';
  for (const P of panels) {
    const vals = h.flatMap((d) => [d[P.key], st.reveal ? d[P.tkey] : null]).filter((v) => v != null);
    const top = Math.max((P.tol ?? 0.2) * 1.6, ...vals) * 1.08;
    const tick = [0.05, 0.1, 0.2, 0.25, 0.5, 1, 2, 5].find((v) => top / v <= 4.5) ?? 5;
    const ymax = Math.ceil(top / tick) * tick;
    const Y = (v) => P.y0 + ph - v / ymax * ph;
    P.Y = Y;
    for (let v = 0; v <= ymax + 1e-9; v += tick) {
      out += `<line x1="${m.l}" x2="${m.l + pw}" y1="${Y(v).toFixed(1)}" y2="${Y(v).toFixed(1)}" style="stroke:${COL.line};stroke-width:1"/>`;
      out += `<text x="${m.l - 8}" y="${(Y(v) + 4).toFixed(1)}" text-anchor="end">${esc(num(v, tick < 0.1 ? 2 : tick < 1 ? (tick === 0.25 ? 2 : 1) : 0))}</text>`;
    }
    if (P.tol) {
      out += `<rect x="${m.l}" y="${Y(P.tol).toFixed(1)}" width="${pw}" height="${(Y(0) - Y(P.tol)).toFixed(1)}" style="fill:rgba(${INK_RGB},.08)"/>`;
      out += `<line x1="${m.l}" x2="${m.l + pw}" y1="${Y(P.tol).toFixed(1)}" y2="${Y(P.tol).toFixed(1)}" style="stroke:rgba(${INK_RGB},.55);stroke-width:1"/>`;
    }
    h.forEach((p, i) => { if (p.turn) out += `<line x1="${X(i).toFixed(1)}" x2="${X(i).toFixed(1)}" y1="${P.y0}" y2="${P.y0 + ph}" style="stroke:${COL.mute};stroke-dasharray:2 3;stroke-width:1"/>`; });
    h.forEach((p, i) => {
      if (!p.reset) return;
      const x = X(i);
      out += `<line x1="${x.toFixed(1)}" x2="${x.toFixed(1)}" y1="${P.y0}" y2="${P.y0 + ph}" style="stroke:${COL.warn};stroke-width:1.5;opacity:.75"/>`;
      out += `<path d="M${(x - 4).toFixed(1)} ${P.y0}h8l-4 5z" style="fill:${COL.warn}"/>`;
    });
    const line = (key, dash) => {
      let d = '', pen = false;
      h.forEach((p, i) => { if (p[key] == null) { pen = false; return; } d += (pen ? 'L' : 'M') + X(i).toFixed(1) + ' ' + Y(p[key]).toFixed(1); pen = true; });
      return d ? `<path d="${d}" style="fill:none;stroke:${dash ? COL.ink2 : P.col};stroke-width:2;stroke-linejoin:round;stroke-linecap:round${dash ? ';stroke-dasharray:5 4;opacity:.75' : ''}"/>` : '';
    };
    if (st.reveal) out += line(P.tkey, true);
    out += line(P.key, false);
    // panel title with key swatch, latest value at the right
    out += `<line x1="${m.l}" x2="${m.l + 14}" y1="${P.y0 - 11}" y2="${P.y0 - 11}" style="stroke:${P.col};stroke-width:2.5"/>`;
    out += `<text x="${m.l + 20}" y="${P.y0 - 6}" style="fill:${COL.ink2}">${esc(P.name)} [${P.unit}]</text>`;
    let lastIdx = -1; for (let i = n - 1; i >= 0; i--) if (h[i][P.key] != null) { lastIdx = i; break; }
    if (lastIdx >= 0) {
      const v = h[lastIdx][P.key];
      out += `<circle cx="${X(lastIdx).toFixed(1)}" cy="${Y(v).toFixed(1)}" r="4" style="fill:${P.col};stroke:${COL.deck};stroke-width:2"/>`;
      out += `<text x="${m.l + pw}" y="${P.y0 - 6}" text-anchor="end" style="fill:${COL.ink};font:600 16px 'Barlow Condensed',sans-serif">${esc(num(v, 2))} ${P.unit}</text>`;
    }
  }
  out += `<text x="${m.l + pw}" y="${H - 4}" text-anchor="end">${esc(t('histFrames'))}</text>`;
  if (!n) out += `<text x="${m.l + pw / 2}" y="${m.t + ph + gap / 2 + 4}" text-anchor="middle">${esc(t('histEmpty'))}</text>`;
  out += `<line id="hx" x1="0" x2="0" y1="${m.t}" y2="${H - m.b}" style="stroke:${COL.ink2};stroke-width:1;opacity:0"/>`;
  svg.innerHTML = out;
  histGeom = { X, n, m, pw, panels };
  const last = [...h].reverse().find((p) => p.c != null);
  $('histSummary').textContent = last ? t('histNow', { c: num(last.c, 2) + ' mm', t: num(last.t, 2) + ' mrad' }) : t('histEmpty');
}
function histHover(ev) {
  const g = histGeom, tip = $('histTip'), svg = $('hist');
  if (!g || g.n < 1) return;
  const rect = svg.getBoundingClientRect(), x = ev.clientX - rect.left;
  const i = Math.max(0, Math.min(g.n - 1, Math.round(((x - g.m.l) / g.pw) * (g.n - 1))));
  const p = st.hist[i]; if (!p) return;
  const xi = g.X(i);
  const hx = svg.querySelector('#hx'); if (hx) { hx.setAttribute('x1', xi); hx.setAttribute('x2', xi); hx.style.opacity = .6; }
  const row = (col, name, v, tv, unit) => `<div><i style="background:${col}"></i>${esc(name)}: <b>${v == null ? '–' : esc(num(v, 2)) + ' ' + unit}</b>${st.reveal && tv != null ? `, ${esc(t('truthWord'))} ${esc(num(tv, 2))} ${unit}` : ''}</div>`;
  tip.innerHTML = `<div>${esc(t('tipFrame', { n: i + 1 }))}${p.turn ? ', ' + esc(t('histTurn')) : ''}${p.reset ? ', ' + esc(t('histReset')) : ''}</div>` + row(COL.prim, 'C', p.c, p.tc, 'mm') + row(COL.sec, 'T', p.t, p.tt, 'mrad');
  tip.hidden = false;
  const tw = tip.offsetWidth, left = xi + 12 + tw > rect.width ? xi - 12 - tw : xi + 12;
  tip.style.left = Math.max(0, left) + 'px';
}
function histLeave() {
  $('histTip').hidden = true;
  const hx = $('hist').querySelector('#hx'); if (hx) hx.style.opacity = 0;
}

// ---------- static pieces that depend on the language ----------
function buildManual() {
  const rows = [['primary', 'manualPrim', ['A', 'B', 'C'], 5, true], ['secondary', 'manualSec', ['1', '2', '3'], 1, false]];
  $('turns').innerHTML = rows.map(([mirror, key, labs, step, cwUp]) => `<div class="manual-row"><p>${esc(t(key))}</p><div class="set">${labs.map((l, i) => {
    const dl = cwUp ? -step : step, dr = cwUp ? step : -step;
    return `<div class="screwpad"><button type="button" data-m="${mirror}" data-i="${i}" data-d="${dl}" aria-label="${esc(t('manualAria', { s: l, d: step, dir: t('left') }))}">${ROT(false)}</button><span class="lbl" aria-hidden="true">${l}</span><button type="button" data-m="${mirror}" data-i="${i}" data-d="${dr}" aria-label="${esc(t('manualAria', { s: l, d: step, dir: t('right') }))}">${ROT(true)}</button></div>`;
  }).join('')}</div></div>`).join('');
}

// schematic donut fields for the explanation
function donut(x, y, R, hx, hy, r = R * 0.42) {
  return `<circle cx="${x}" cy="${y}" r="${R}" style="fill:#bfb9ad"/><circle cx="${(x + hx).toFixed(1)}" cy="${(y + hy).toFixed(1)}" r="${r.toFixed(1)}" style="fill:${COL.well}"/>`
    + `<circle cx="${x}" cy="${y}" r="${R}" style="fill:none;stroke:${COL.prim};stroke-width:1.6"/><circle cx="${(x + hx).toFixed(1)}" cy="${(y + hy).toFixed(1)}" r="${r.toFixed(1)}" style="fill:none;stroke:${COL.sec};stroke-width:1.6"/>`;
}
function field(fn) {
  let s = '<svg viewBox="0 0 320 180" aria-hidden="true">';
  for (let j = 0; j < 3; j++) for (let i = 0; i < 3; i++) s += fn(70 + i * 90, 38 + j * 52, i - 1, j - 1);
  return s + '</svg>';
}
function buildDiagrams() {
  $('figComa').innerHTML = field((x, y) => donut(x, y, 19, 5.4, -3.4));
  $('figTilt').innerHTML = field((x, y, i) => donut(x, y, 15 + (i + 1) * 4.5, 0, 0));
  $('figCC').innerHTML = field((x, y, i, j) => donut(x, y, 19, i * 6, j * 4.4));
  const lbl = (x, y, txt, cls = '') => `<text x="${x}" y="${y}" text-anchor="middle" class="${cls}" style="fill:${COL.mute};font:13px ${FONT}">${esc(txt)}</text>`;
  const head = (x, y, txt) => `<text x="${x}" y="${y}" text-anchor="middle" style="fill:${COL.ink2};font:600 16px 'Barlow Condensed',sans-serif">${esc(txt)}</text>`;
  let s = '<svg viewBox="0 0 480 200" aria-hidden="true">';
  s += head(120, 24, t('sidesComa')) + head(360, 24, t('sidesPar')) + lbl(120, 42, t('sidesComaSub')) + lbl(360, 42, t('sidesParSub'));
  s += `<line x1="240" x2="240" y1="12" y2="188" style="stroke:${COL.line};stroke-width:1"/>`;
  s += donut(75, 104, 30, 7, 0) + donut(165, 104, 30, 7, 0);
  s += donut(315, 104, 30, -7, 0) + donut(405, 104, 30, 7, 0);
  for (const [x, w] of [[75, 'dIntra'], [165, 'dExtra'], [315, 'dIntra'], [405, 'dExtra']]) s += lbl(x, 160, t(w));
  const arrow = (x, dir) => `<path d="M${x - 10 * dir} 178 h${20 * dir} m${-6 * dir} -5 l${6 * dir} 5 l${-6 * dir} 5" style="fill:none;stroke:${COL.ink2};stroke-width:1.6;stroke-linecap:round;stroke-linejoin:round"/>`;
  s += arrow(75, 1) + arrow(165, 1) + arrow(315, -1) + arrow(405, 1);
  $('figSides').innerHTML = s + '</svg>';
}

// error bars relative to the tolerance (numbers from docs/methode.md)
const TOL = { f375: { C: 0.18, T: 0.64 }, f5: { C: 0.43, T: 1.1 } };
const SIDES = [
  ['plan1', 'f375', 0.013, 0.024, 0.08, 0.09],
  ['plan2', 'f375', 0.011, 0.023, 0.07, 0.20],
  ['plan3', 'f375', 0.055, 0.070, 0.13, 0.30],
  ['plan4', 'f375', 0.020, 0.034, 0.29, 0.37],
  ['plan5', 'f375', 0.116, 0.132, 0.29, 0.43],
];
const ACC = [
  ['cond1', 'f375', 0.016, 0.028, 0.09, 0.26],
  ['cond2', 'f375', 0.023, 0.035, 0.13, 0.16],
  ['cond3', 'f375', 0.019, 0.027, 0.10, 0.14],
  ['cond4', 'f375', 0.017, 0.029, 0.13, 0.18],
];
function barTable(rows, capKey, noteKey, headKey) {
  const AX = 1.3; // axis end = 130 % of the tolerance
  const dp = (v) => (v < 0.2 ? 3 : 2); // as quoted in docs/methode.md
  const cell = (cls, med, q, tl, unit) => {
    const wm = Math.min(1, med / tl / AX) * 100, wq = Math.min(1, q / tl / AX) * 100, over = q / tl > AX;
    const fmt = (v) => num(v, unit === 'mm' ? dp(v) : 2);
    const aria = t('barAria', { m: fmt(med) + ' ' + unit, q: fmt(q) + ' ' + unit, t: num(tl, 2) + ' ' + unit });
    return `<div class="bar ${cls}" role="img" aria-label="${esc(aria)}"><span class="axis"></span><span class="q90" style="left:0;width:${wq.toFixed(1)}%"></span><span class="med" style="width:${wm.toFixed(1)}%"></span><span class="tol" style="left:${(100 / AX).toFixed(1)}%"></span>${over ? '<span class="over"></span>' : ''}</div>`
      + `<span class="bar-val" aria-hidden="true">${fmt(med)} / ${fmt(q)} <small>${unit}</small></span>`;
  };
  const keys = `<ul class="bar-keys" aria-hidden="true"><li><span class="km"></span>${esc(t('keyMed'))}</li><li><span class="kq"></span>${esc(t('keyQ90'))}</li><li><span class="kt"></span>${esc(t('keyTol'))}</li></ul>`;
  return `<div><h3 class="h-small">${esc(t(capKey))}</h3><p class="bars-cap">${esc(t(noteKey))}</p></div>${keys}`
    + `<table class="bars"><caption class="vh">${esc(t(capKey))}</caption><thead><tr><th scope="col">${esc(t(headKey))}</th><th scope="col">${esc(t('thC'))}</th><th scope="col">${esc(t('thT'))}</th></tr></thead><tbody>`
    + rows.map(([k, sc, cm, cq, tm, tq]) => `<tr><th scope="row">${esc(t(k))}</th><td data-label="${esc(t('thC'))}">${cell('c', cm, cq, TOL[sc].C, 'mm')}</td><td data-label="${esc(t('thT'))}">${cell('t', tm, tq, TOL[sc].T, 'mrad')}</td></tr>`).join('')
    + '</tbody></table>';
}
function buildBarTables() {
  $('sidesTable').innerHTML = barTable(SIDES, 'sidesCap', 'sidesCapNote', 'thPlan');
  $('accTable').innerHTML = barTable(ACC, 'errCap', 'errCapNote', 'thCond');
}

// ---------- screw positions (azimuth of screw A / screw 1, 0 = towards the focuser) ----------
const ANG = [['angP', 'angPNum', 'primaryScrewAngle', 'primaryScrews'], ['angS', 'angSNum', 'secondaryScrewAngle', 'secondaryScrews']];
const wrap180 = (a) => ((((a + 180) % 360) + 360) % 360) - 180;
const clampAng = (v) => Math.max(-180, Math.min(180, Math.round(+v || 0)));
function wireAngles() {
  st.angPending = {};
  for (const [rid, nid, key] of ANG) {
    const rg = $(rid), nb = $(nid);
    const commit = (v) => { const a = clampAng(v); rg.value = a; nb.value = a; st.angPending[key] = a; setCfg({ [key]: a }); };
    rg.oninput = () => { nb.value = rg.value; };
    rg.onchange = () => commit(rg.value);
    nb.onchange = () => commit(nb.value);
  }
}
// follow the engine (r.sc) unless the visitor has a change in flight or is editing the field
function syncAngles(r) {
  for (const [rid, nid, key, sk] of ANG) {
    const a = r.sc?.[sk]?.angles?.[0];
    if (a === undefined) continue;
    const v = Math.round(wrap180(a));
    if (st.angPending[key] !== undefined) {
      if (Math.abs(wrap180(v - st.angPending[key])) < 0.5) delete st.angPending[key];
      else continue;
    }
    const rg = $(rid), nb = $(nid);
    if (document.activeElement === rg || document.activeElement === nb) continue;
    if (+nb.value !== v) { rg.value = v; nb.value = v; }
  }
}

// ---------- mini view ----------
function updateMini() {
  const show = !!st.last && !mini.closed && (!!mini.pip || (!st.frameVisible && st.inView));
  if (show !== mini.shown) {
    mini.shown = show;
    mini.el.classList.toggle('show', show);
    if (show) { paintMini(); kick(); }
  }
  $('miniOpt').setAttribute('aria-pressed', String(!mini.closed));
}
function fitCanvas(c) {
  const w = c.clientWidth, h = c.clientHeight;
  if (!w || !h) return null;
  const dpr = (c.ownerDocument.defaultView || window).devicePixelRatio || 1;
  const bw = Math.round(w * dpr), bh = Math.round(h * dpr);
  if (c.width !== bw || c.height !== bh) { c.width = bw; c.height = bh; }
  return c.getContext('2d');
}
function drawMiniFrame() {
  if (mini.collapsed && !mini.pip) return;
  const g = fitCanvas(M.frame);
  if (!g || !cv.width) return;
  g.drawImage(cv, 0, 0, cv.width, cv.height, 0, 0, M.frame.width, M.frame.height);
}
function drawMiniDonut(idx) {
  if (!mini.shown && !mini.pip) return;
  const s = st.stamps.find((x) => x.name === 'c') || st.stamps[0];
  if (!s || !fitCanvas(M.donut)) return;
  drawStamp(M.donut, s, idx);
}
const biggest = (arr) => (arr && arr.length ? arr.reduce((a, b) => (Math.abs(b.deg) > Math.abs(a.deg) ? b : a)) : null);
function screwShort(s, cwMeansUp) {
  if (!s) return t('mpWait');
  if (Math.abs(s.deg) <= Math.max(s.errDeg ?? 0, 0.5)) return '≈ 0°';
  const v = Math.abs(s.deg) < 10 ? num(Math.abs(s.deg), 1) : String(Math.round(Math.abs(s.deg)));
  return `${s.label} ${v}° ${(s.deg > 0) === cwMeansUp ? t('right') : t('left')}`;
}
function paintMini() {
  const r = st.last;
  if (!r || (!mini.shown && !mini.pip)) return;
  drawMiniFrame();
  drawMiniDonut(animating() ? Math.max(0, anim.last) : null);
  const note = performance.now() < st.resetNoteUntil;
  setBadge(M.stab, note ? { cls: 'warn', icon: ICON.warn, text: t('stReset'), detail: '' } : stabInfo(r), false);
  M.phase.textContent = phaseText(r.workflow, r, true);
  const ms = r.meas;
  const val = (name, v, unit, tl) => (v == null ? `<i>${name}</i>${esc(t('mpWait'))}`
    : `<i>${name}</i>${esc(num(v, 2))}<small>${unit}</small>${v <= tl ? `<span class="tolok">${ICON.ok}<span class="vh">${esc(t('inTol', { v: num(tl, 2) + ' ' + unit }))}</span></span>` : ''}`);
  M.c.innerHTML = val('C', ms ? len(ms.C) : null, 'mm', r.tol.C);
  M.t.innerHTML = val('T', ms ? len(ms.T) * 1e3 : null, 'mrad', r.tol.T * 1e3);
  M.screws.innerHTML = `<b>${esc(t('mpPrim'))}</b> ${esc(screwShort(biggest(r.advice?.primary), true))}&emsp;<b>${esc(t('mpSec'))}</b> ${esc(screwShort(biggest(r.advice?.secondary), false))}`;
}
function miniLabels() {
  M.fold.setAttribute('aria-label', t(mini.collapsed ? 'miniExpand' : 'miniCollapse'));
  M.fold.setAttribute('aria-expanded', String(!mini.collapsed));
  M.close.setAttribute('aria-label', t(mini.pip ? 'miniBack' : 'miniClose'));
  M.close.title = M.close.getAttribute('aria-label');
}
// persist only on a real toggle, so phones keep their collapsed default until the visitor chooses
function setFold(collapsed, persist = false) {
  mini.collapsed = collapsed;
  mini.el.classList.toggle('collapsed', collapsed && !mini.pip);
  if (persist) ss.set('cn-mini-fold', collapsed ? '1' : '0');
  miniLabels();
  paintMini();
}
// Document Picture-in-Picture: move the mini view into its own always-on-top window
async function openPip() {
  const dpip = window.documentPictureInPicture;
  if (!dpip || mini.pip) return;
  let pw;
  try { pw = await dpip.requestWindow({ width: 400, height: 430 }); } catch (e) { return; }
  const d = pw.document;
  for (const l of document.querySelectorAll('link[rel="stylesheet"]')) { const n = d.createElement('link'); n.rel = 'stylesheet'; n.href = l.href; d.head.append(n); }
  d.title = t('pageTitle');
  d.documentElement.lang = st.lang;
  d.documentElement.className = root.className;
  d.body.className = 'pip-body';
  d.body.append(document.querySelector('.defs').cloneNode(true));
  mini.pip = pw;
  mini.el.classList.add('in-pip'); mini.el.classList.remove('collapsed');
  d.body.append(mini.el);
  M.pipBtn.hidden = true;
  pw.addEventListener('pagehide', pipClosed, { once: true });
  pw.addEventListener('resize', () => paintMini());
  miniLabels(); updateMini(); paintMini(); kick(); requestStep();
}
function pipClosed() {
  mini.pip = null;
  mini.el.classList.remove('in-pip');
  document.body.append(mini.el);
  M.pipBtn.hidden = !('documentPictureInPicture' in window);
  setFold(mini.collapsed); updateMini(); kick(); requestStep();
}

// ---------- controls ----------
const baseFocus = () => (st.pendingFocus !== null ? st.pendingFocus : st.last ? st.last.settings.focus : 2);
const round2 = (v) => Math.round(v * 100) / 100;
function moveFocus(cfg, target) {
  setCfg(cfg);
  st.pendingFocus = round2(target);
  if (st.last && Math.abs(st.last.settings.focus - st.pendingFocus) < 1e-6) st.pendingFocus = null;
  if (st.last) { paintFocuser(st.last); drawRail(); }
}
function updateBf() {
  const v = +$('bf').value;
  $('bfOut').textContent = signed(v, 1) + ' mm';
  $('bf').disabled = !$('cc').checked;
}
const nearest = (sel, v) => { let best = sel.options[0]; for (const o of sel.options) if (Math.abs(+o.value - v) < Math.abs(+best.value - v)) best = o; return best.value; };

function wire() {
  $('run').onclick = () => { st.running = !st.running; requestStep(); updateRunState(); };
  $('mode').onchange = (ev) => { st.mode = ev.target.value; setCfg({ mode: st.mode }); };
  $('exp').onchange = (ev) => setCfg({ exp: +ev.target.value });
  $('restart').onclick = () => setCfg({ resetMeasurement: true });
  document.querySelectorAll('[data-fm]').forEach((b) => { b.onclick = () => { const d = +b.dataset.fm; moveFocus({ focusMove: d }, baseFocus() + d); }; });
  $('fFlip').onclick = () => { const f = -baseFocus(); moveFocus({ focus: f }, f); };
  $('fZero').onclick = () => moveFocus({ focus: 0 }, 0);
  $('tips').onclick = (ev) => {
    const b = ev.target.closest('button[data-tip]'); if (!b) return;
    const tip = st.tips[+b.dataset.tip]; if (!tip || !tip.action) return;
    const a = tip.action;
    if (a.defocusMM) { const v = Math.round(a.defocusMM * 10) / 10; moveFocus({ defocusMM: v }, (baseFocus() < 0 ? -1 : 1) * v); }
    if (a.flip) { const f = -baseFocus(); moveFocus({ focus: f }, f); }
    if (a.expFactor || a.exp) {
      const v = nearest($('exp'), a.exp ?? +$('exp').value * a.expFactor);
      $('exp').value = v; setCfg({ exp: +v });
    }
  };
  document.querySelectorAll('input[name="scope"]').forEach((el) => { el.onchange = () => { if (el.checked) { st.hist = []; setCfg({ scopeKey: el.value }); drawHist(); } }; });
  $('seeing').onchange = (ev) => setCfg({ seeing: ev.target.value });
  $('bf').oninput = updateBf;
  $('bf').onchange = (ev) => setCfg({ backfocus: +ev.target.value });
  $('cc').onchange = (ev) => { setCfg({ cc: ev.target.checked }); updateBf(); };
  $('reveal').onchange = (ev) => { st.reveal = ev.target.checked; $('tool').classList.toggle('reveal', st.reveal); paint(); };
  document.querySelectorAll('input[name="wf"]').forEach((el) => {
    el.onchange = () => { if (!el.checked) return; st.wfPending = el.value; setCfg({ workflow: el.value }); if (st.last) { paintWorkflow(st.last); st.tipsKey = ''; paintTips(st.last); } };
  });
  $('remeasure').onclick = () => setCfg({ remeasure: true });
  wireAngles();
  // mini view
  M.pipBtn.hidden = !('documentPictureInPicture' in window);
  M.pipBtn.onclick = openPip;
  M.fold.onclick = () => setFold(!mini.collapsed, true);
  M.close.onclick = () => {
    if (mini.pip) { mini.pip.close(); return; }
    mini.closed = true; ss.set('cn-mini-closed', '1'); updateMini();
  };
  M.jump.onclick = () => {
    if (mini.pip) window.focus();
    $('frame').scrollIntoView({ behavior: reduceMQ.matches ? 'auto' : 'smooth', block: 'center' });
  };
  $('miniOpt').onclick = () => {
    mini.closed = !mini.closed; ss.set('cn-mini-closed', mini.closed ? '1' : '0');
    if (mini.closed && mini.pip) mini.pip.close();
    updateMini();
  };
  setFold(mini.collapsed);
  reduceMQ.addEventListener?.('change', () => { paintLupe(); kick(); });
  $('apply').onclick = () => send && send({ type: 'apply', err: 0.2 });
  $('rand').onclick = () => setCfg({ randomize: true });
  $('turns').onclick = (ev) => {
    const b = ev.target.closest('button[data-m]'); if (!b || !send) return;
    send({ type: 'screw', mirror: b.dataset.m, idx: +b.dataset.i, deg: +b.dataset.d });
  };
  document.querySelectorAll('[data-lang]').forEach((b) => { b.onclick = () => applyLang(b.dataset.lang, true); });
  $('redBtn').onclick = () => setRed(!root.classList.contains('red'));
  const plot = $('histPlot');
  plot.addEventListener('pointermove', histHover);
  plot.addEventListener('pointerdown', histHover);
  plot.addEventListener('pointerleave', histLeave);

  // only simulate while the demo can be seen
  if ('IntersectionObserver' in window) {
    new IntersectionObserver((ents) => { st.inView = ents[ents.length - 1].isIntersecting; requestStep(); updateMini(); }, { rootMargin: '120px' }).observe($('tool'));
    // the mini view appears once most of the live frame has scrolled away
    new IntersectionObserver((ents) => {
      const e = ents[ents.length - 1];
      st.frameVisible = e.isIntersecting && e.intersectionRatio >= 0.2;
      updateMini();
    }, { threshold: [0, 0.2, 0.6] }).observe($('frame'));
    new IntersectionObserver((ents) => { st.lupeVisible = ents[ents.length - 1].isIntersecting; }).observe($('lupe'));
  }
  document.addEventListener('visibilitychange', () => { st.pageVisible = !document.hidden; requestStep(); });
  let raf = 0;
  new ResizeObserver(() => { cancelAnimationFrame(raf); raf = requestAnimationFrame(() => { drawLive(); drawHist(); drawRail(); paintMini(); }); }).observe(document.body);
}
function setRed(on) {
  root.classList.toggle('red', on);
  if (mini.pip) mini.pip.document.documentElement.classList.toggle('red', on);
  $('redBtn').setAttribute('aria-pressed', String(on));
  try { localStorage.setItem('cn-red', on ? '1' : '0'); } catch (e) { /* private mode */ }
}

// ---------- start ----------
function start() {
  try { if (localStorage.getItem('cn-red') === '1') setRed(true); } catch (e) { /* storage unavailable */ }
  wire();
  applyLang(initialLang());
  root.classList.remove('i18n-pending');
  boot();
}
start();
