// Wafra.Web host helpers (ES module, imported by WebPlatformServices / LocalStorageWafraStore).
// Plain web APIs only; every function is defensive and never throws for "unsupported".

// ---------- storage (localStorage) ----------
// Stored value = an envelope written as a plain string (the state JSON is never parsed/re-serialized in JS,
// so no number precision can be lost):
//   {"wafraStore":1,"rev":<n>,"gen":"<ledger generation>","savedAt":"<iso>","state":<state JSON>}
// "rev" increases by one on every save; saves are compare-and-swap on rev AND gen (W02/W70), inside a cross-tab lock.
// "gen" is a new ID for every new ledger (first run, Delete all data, recovery): a tab still holding a snapshot of a deleted
// ledger can never save it over the new one, even though the new ledger's revisions restart at 1. Envelopes written before
// W70 have no "gen": they read as LEGACY_GEN.
const ENVELOPE_RE = /^\{"wafraStore":1,"rev":(\d+),/;
const GEN_RE = /^\{"wafraStore":1,"rev":\d+,"gen":"([A-Za-z0-9_-]{1,64})",/;
const GEN_OK = /^[A-Za-z0-9_-]{1,64}$/;
export const LEGACY_GEN = 'legacy';
const FORCE = -1; // expectedRev that overwrites whatever is stored (explicit reset/recovery only)

function parseRev(raw) {
  if (raw === null) return null;
  const m = ENVELOPE_RE.exec(raw);
  if (m) return Number(m[1]);
  return 0; // legacy (pre-envelope) value or garbage: the C# side decides whether it is readable
}

/** W70: the envelope's ledger generation; null = absent key, legacy envelope or pre-envelope value. */
function parseGen(raw) {
  if (raw === null || raw === undefined) return null;
  const m = GEN_RE.exec(raw);
  return m ? m[1] : null;
}

/**
 * W03: distinguishes "really absent" from "could not read".
 * Returns { status: 'missing' } | { status: 'ok', value, rev } | { status: 'error', error }.
 */
export function storageRead(key) {
  let raw;
  try {
    raw = window.localStorage.getItem(key);
  } catch (e) {
    return { status: 'error', error: (e && e.name) || 'Error' };
  }
  if (raw === null) return { status: 'missing' };
  return { status: 'ok', value: raw, rev: parseRev(raw), gen: parseGen(raw) };
}

/** Plain write (stash copies such as "<key>.unsaved"). Returns '' on success or an error name. */
export function storageSet(key, value) {
  try { window.localStorage.setItem(key, value); return ''; }
  catch (e) { return (e && e.name) || 'Error'; }
}

/** W64: every localStorage key (Delete all data picks Wafra's own keys in C#). null if storage is unusable. */
export function storageKeys() {
  try {
    const keys = [];
    for (let i = 0; i < window.localStorage.length; i++) keys.push(window.localStorage.key(i));
    return keys;
  } catch (e) { return null; }
}

/** W31: ResetAsync removes the unreadable value (after copying it) so the next save is a first-run save. */
export function storageRemove(key) {
  try { window.localStorage.removeItem(key); return ''; }
  catch (e) { return (e && e.name) || 'Error'; }
}

function sleep(ms) { return new Promise(r => setTimeout(r, ms)); }

// Cross-tab mutual exclusion: Web Locks API where available (all current browsers), otherwise a
// best-effort localStorage lease (token + expiry, verified after writing) for old Safari (< 15.4).
async function withLock(name, fn) {
  if (navigator.locks && typeof navigator.locks.request === 'function') {
    return navigator.locks.request(name, { mode: 'exclusive' }, fn);
  }
  const lockKey = name + '.lock';
  const token = Math.random().toString(36).slice(2) + Date.now().toString(36);
  const deadline = Date.now() + 5000;
  for (;;) {
    let held = null;
    try { held = window.localStorage.getItem(lockKey); } catch (e) { break; /* storage unusable: run unlocked */ }
    const expired = !held || Number(held.split(':')[1] || 0) < Date.now();
    if (expired) {
      try { window.localStorage.setItem(lockKey, token + ':' + (Date.now() + 3000)); } catch (e) { break; }
      await sleep(15); // let a competing tab's write land, then verify we still own the lease
      let now = null;
      try { now = window.localStorage.getItem(lockKey); } catch (e) { break; }
      if (now && now.startsWith(token + ':')) {
        try { return await fn(); }
        finally { try { if ((window.localStorage.getItem(lockKey) || '').startsWith(token + ':')) window.localStorage.removeItem(lockKey); } catch (e) { /* ignore */ } }
      }
    }
    if (Date.now() > deadline) break;
    await sleep(25 + Math.random() * 25);
  }
  return fn(); // could not get the lease in 5 s (stuck tab): proceed; the CAS check below still applies
}

/**
 * W02/W70: compare-and-swap save. expectedRev: the revision this tab loaded/saved last (null = the key was absent;
 * -1 = force overwrite after an explicit reset). gen: the generation of the ledger the snapshot belongs to; for an
 * existing ledger it must equal the stored one (a missing "gen" = LEGACY_GEN), for a first-run save it becomes the new
 * ledger's generation. Builds the envelope around stateJson without parsing it.
 * Returns { status: 'ok', rev } | { status: 'conflict', rev } | { status: 'error', error }.
 */
export function storageCas(key, expectedRev, gen, stateJson) {
  if (typeof gen !== 'string' || !GEN_OK.test(gen)) return Promise.resolve({ status: 'error', error: 'BadGeneration' });
  return withLock('wafra-store:' + key, async () => {
    let raw;
    try { raw = window.localStorage.getItem(key); }
    catch (e) { return { status: 'error', error: (e && e.name) || 'Error' }; }
    const current = parseRev(raw);
    if (expectedRev !== FORCE) {
      const same = (expectedRev === null || expectedRev === undefined)
        ? current === null
        : current === expectedRev && (parseGen(raw) || LEGACY_GEN) === gen;
      if (!same) return { status: 'conflict', rev: current };
    }
    const rev = (current === null ? 0 : current) + 1;
    const value = '{"wafraStore":1,"rev":' + rev + ',"gen":"' + gen + '","savedAt":"' + new Date().toISOString() + '","state":' + stateJson + '}';
    try { window.localStorage.setItem(key, value); }
    catch (e) { return { status: 'error', error: (e && e.name) || 'Error' }; }
    return { status: 'ok', rev };
  });
}

let storageListener = null;
/** W02: the 'storage' event fires in the OTHER tabs of the same origin when one tab writes the key. */
export function watchStorage(key, dotnetRef) {
  unwatchStorage();
  storageListener = (e) => {
    if (e.storageArea !== window.localStorage) return;
    if (e.key === key || e.key === null /* clear() */) {
      dotnetRef.invokeMethodAsync('OnExternalChange').catch(() => { });
    }
  };
  window.addEventListener('storage', storageListener);
}
export function unwatchStorage() {
  if (storageListener) window.removeEventListener('storage', storageListener);
  storageListener = null;
}

/** Ask the browser not to evict our storage under pressure (best-effort; Chrome/Edge/Firefox). */
export async function persistStorage() {
  try {
    if (navigator.storage && navigator.storage.persist && !(await navigator.storage.persisted())) {
      return await navigator.storage.persist();
    }
  } catch (e) { /* ignore */ }
  return false;
}

// ---------- share / download ----------
function isTouchDevice() {
  try { return window.matchMedia('(pointer: coarse)').matches; } catch (e) { return false; }
}

/**
 * On phones, use the Web Share API with a file when available (WhatsApp, Files...).
 * Otherwise (desktop, or share unsupported/failed) download through a Blob URL.
 * Returns 'shared' | 'downloaded' | 'cancelled'.
 */
export async function shareOrDownload(fileName, content, mime) {
  const type = mime || 'application/json';
  const blob = new Blob([content], { type: type + ';charset=utf-8' });
  try {
    if (isTouchDevice() && typeof File === 'function' && navigator.canShare) {
      const file = new File([blob], fileName, { type });
      if (navigator.canShare({ files: [file] })) {
        await navigator.share({ files: [file], title: fileName });
        return 'shared';
      }
    }
  } catch (e) {
    if (e && e.name === 'AbortError') return 'cancelled';
    // NotAllowedError (no user activation) etc. → fall through to download
  }
  const url = URL.createObjectURL(blob);
  try {
    const a = document.createElement('a');
    a.href = url;
    a.download = fileName;
    a.rel = 'noopener';
    a.style.display = 'none';
    document.body.appendChild(a);
    a.click();
    a.remove();
  } finally {
    setTimeout(() => URL.revokeObjectURL(url), 30000);
  }
  return 'downloaded';
}

// ---------- file picker ----------
/** Opens a file chooser; resolves with the file text, or null when cancelled. */
export function pickTextFile(accept) {
  return new Promise((resolve) => {
    let done = false;
    const input = document.createElement('input');
    input.type = 'file';
    input.accept = accept || '.json,application/json,text/plain,.txt,.csv';
    input.style.display = 'none';
    const finish = (v) => {
      if (done) return;
      done = true;
      window.removeEventListener('focus', onFocus);
      input.remove();
      resolve(v);
    };
    input.addEventListener('change', async () => {
      const f = input.files && input.files[0];
      if (!f) { finish(null); return; }
      try { finish(await f.text()); } catch (e) { finish(null); }
    });
    // Modern browsers fire 'cancel'; older ones: detect via window refocus without a selection.
    input.addEventListener('cancel', () => finish(null));
    const onFocus = () => setTimeout(() => { if (!input.files || input.files.length === 0) finish(null); }, 1000);
    window.addEventListener('focus', onFocus);
    document.body.appendChild(input);
    input.click();
  });
}

// ---------- haptics / links ----------
export function vibrate(ms) {
  try { if (typeof navigator.vibrate === 'function') navigator.vibrate(ms || 10); } catch (e) { /* ignore */ }
}

export function openUrl(url) {
  try {
    // Note: passing 'noopener' makes window.open() return null, so detach the opener manually instead.
    const w = window.open(url, '_blank');
    if (w) { try { w.opener = null; } catch (e) { /* ignore */ } }
    else window.location.href = url; // popup blocked (e.g. some standalone PWAs)
  } catch (e) { /* ignore */ }
}

// ---------- Notifications (SPEC v4 B, web) ----------
// Honest limits (docs/NOTIFICATIONS.md): no server push. Reminders fire only while a tab / the installed PWA is open
// (timers for items due in the next 24 h), plus a catch-up on open for reminders that came due while closed.
const NOTIF_KEY = 'wafra.notif.v1';
const LEDGER_KEY = 'wafra.net.v1';
const NOTIF_WINDOW_MS = 24 * 3600 * 1000;
const RESET_CHANNEL = 'wafra-reset';
let notifTimers = [];
let notifRef = null;
const plainNotifs = new Set(); // W72: reminders shown with `new Notification` (no service worker) in THIS tab
let resetChannel = null;

/** W72: generation of the stored ledger right now (null = no ledger, e.g. just deleted; legacy envelope = LEGACY_GEN). */
export function currentLedgerGen() {
  let raw = null;
  try { raw = window.localStorage.getItem(LEDGER_KEY); } catch (e) { return null; }
  if (raw === null) return null;
  return parseGen(raw) || LEGACY_GEN;
}

export function notifPermission() {
  if (typeof Notification === 'undefined') return 'unsupported';
  return Notification.permission; // 'granted' | 'denied' | 'default'
}

export async function notifRequest() {
  if (typeof Notification === 'undefined') return 'unsupported';
  if (Notification.permission !== 'default') return Notification.permission;
  try { return await Notification.requestPermission(); } catch (e) { return 'denied'; }
}

async function notifShow(n) {
  if (notifPermission() !== 'granted') return false;
  const opts = { body: n.body, tag: n.key, icon: 'icon-192.png', badge: 'icon-192.png', data: { link: n.link || 'wafra://home' } };
  try {
    if ('serviceWorker' in navigator) {
      const reg = await navigator.serviceWorker.getRegistration();
      if (reg) { await reg.showNotification(n.title, opts); return true; }
    }
  } catch (e) { /* fall back below */ }
  try {
    const plain = new Notification(n.title, opts);
    plainNotifs.add(plain);
    plain.onclose = () => plainNotifs.delete(plain);
    plain.onclick = () => { window.focus(); deliverLink(opts.data.link); plain.close(); plainNotifs.delete(plain); };
    return true;
  } catch (e) { return false; } // e.g. Android Chrome requires the service-worker path
}

function deliverLink(link) {
  if (notifRef && typeof link === 'string' && link.startsWith('wafra:')) notifRef.invokeMethodAsync('OnNotificationLink', link).catch(() => { });
}

/** W72: this tab's own reminder state: every timer stopped, every plain notification it showed closed. Returns errors. */
function clearLocalReminders() {
  const errors = [];
  notifTimers.forEach(clearTimeout);
  notifTimers = [];
  for (const n of [...plainNotifs]) {
    try { n.close(); } catch (e) { errors.push('plain:' + ((e && e.name) || 'Error')); }
    plainNotifs.delete(n);
  }
  return errors;
}

/** W72: other tabs of this site hear Delete all data on a BroadcastChannel and drop their timers / plain notifications. */
export function listenForReset() {
  if (resetChannel || typeof BroadcastChannel !== 'function') return !!resetChannel;
  try {
    resetChannel = new BroadcastChannel(RESET_CHANNEL);
    resetChannel.onmessage = (e) => { if (e && e.data && e.data.type === 'wafra-reset') clearLocalReminders(); };
    return true;
  } catch (e) { resetChannel = null; return false; }
}

/** Called once by WebNotificationService: taps forwarded by the service worker reach .NET. */
export function notifInit(dotnetRef) {
  notifRef = dotnetRef;
  listenForReset();
  if ('serviceWorker' in navigator && !window.__wafraSwMsg) {
    window.__wafraSwMsg = true;
    navigator.serviceWorker.addEventListener('message', (e) => {
      if (e.data && e.data.type === 'wafra-link') deliverLink(e.data.link);
    });
  }
}

function loadNotifState() {
  try { return JSON.parse(localStorage.getItem(NOTIF_KEY) || 'null') || { items: [], shown: [] }; }
  catch (e) { return { items: [], shown: [] }; }
}

/**
 * items: [{ key, fireAt: 'yyyy-MM-ddTHH:mm:ss' (local), title, body, link }]. Replaces every timer.
 * W72: the schedule is bound to the ledger generation stored right now; a timer (or a catch-up) whose ledger was deleted or
 * replaced since (in this tab or another) shows nothing.
 * Returns the number of reminders armed for this session.
 */
export async function notifSchedule(items) {
  listenForReset();
  notifTimers.forEach(clearTimeout);
  notifTimers = [];
  const now = Date.now();
  const gen = currentLedgerGen();
  const prev = loadNotifState();
  const shown = new Set(prev.shown || []);

  // Catch-up on open: reminders that came due while the app was closed (last 24 h, max 3, each once), same ledger only.
  if (notifPermission() === 'granted' && gen !== null && prev.gen === gen) {
    const missed = (prev.items || [])
      .filter(n => !shown.has(n.key))
      .filter(n => { const t = new Date(n.fireAt).getTime(); return t <= now && t > now - NOTIF_WINDOW_MS; })
      .slice(0, 3);
    for (const n of missed) { if (await notifShow(n)) shown.add(n.key); }
  }

  let armed = 0;
  for (const n of (items || [])) {
    const delay = new Date(n.fireAt).getTime() - now;
    if (!(delay > 0) || delay > NOTIF_WINDOW_MS) continue;
    notifTimers.push(setTimeout(async () => {
      if (gen === null || currentLedgerGen() !== gen) return; // the ledger was deleted/replaced: stay silent
      const st = loadNotifState();
      if ((st.shown || []).includes(n.key)) return;
      if (await notifShow(n)) {
        st.shown = [...(st.shown || []), n.key].slice(-200);
        try { localStorage.setItem(NOTIF_KEY, JSON.stringify(st)); } catch (e) { }
      }
    }, delay));
    armed++;
  }
  try { localStorage.setItem(NOTIF_KEY, JSON.stringify({ gen, items: items || [], shown: [...shown].slice(-200) })); } catch (e) { }
  return armed;
}

/**
 * W64/W72 Delete all data: stop this tab's timers and close its plain notifications, tell every other open tab to do the
 * same (BroadcastChannel; their timers also re-check the ledger generation), forget the schedule, and close the reminders
 * the service worker shows. Returns { ok, errors }: errors (never swallowed) are reported to the purge, which then keeps
 * its "deletion in progress" marker and retries on the next start.
 */
export async function notifClear() {
  const errors = clearLocalReminders();
  try {
    if (typeof BroadcastChannel === 'function') {
      const ch = new BroadcastChannel(RESET_CHANNEL);
      ch.postMessage({ type: 'wafra-reset' });
      ch.close();
    }
  } catch (e) { errors.push('broadcast:' + ((e && e.name) || 'Error')); }
  try { localStorage.removeItem(NOTIF_KEY); } catch (e) { errors.push('schedule:' + ((e && e.name) || 'Error')); }
  try {
    if ('serviceWorker' in navigator) {
      const reg = await navigator.serviceWorker.getRegistration();
      if (reg && reg.getNotifications) {
        for (const n of await reg.getNotifications()) {
          try { n.close(); } catch (e) { errors.push('sw-close:' + ((e && e.name) || 'Error')); }
        }
      }
    }
  } catch (e) { errors.push('sw:' + ((e && e.name) || 'Error')); }
  return { ok: errors.length === 0, errors };
}

export async function notifTest(title, body) {
  return notifShow({ key: 'wafra-test', title, body, link: 'wafra://settings/notifications' });
}
