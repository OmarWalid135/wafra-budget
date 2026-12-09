/* Tests for src/Wafra.Web/wwwroot/js/wafra-web.js (W70 ledger generation CAS, W72 reminder cleanup across tabs).
   Run: node tests/wafra-web.test.mjs (also run by tests/core.test.js). Browser APIs are faked: localStorage, Notification,
   navigator.serviceWorker, timers. Two "tabs" = two separate instances of the module sharing one localStorage and
   talking over Node's real BroadcastChannel. */
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const source = fs.readFileSync(path.join(here, '..', 'src', 'Wafra.Web', 'wwwroot', 'js', 'wafra-web.js'), 'utf8');
// one module instance per "tab" (a data: URL is always an ES module, and the comment makes each URL distinct)
const loadTab = (name) => import('data:text/javascript,' + encodeURIComponent(source + '\n// tab ' + name));

let passed = 0, failed = 0, section = '';
const group = (n) => { section = n; };
const ok = (c, m) => { if (c) passed++; else { failed++; console.error('FAIL [' + section + '] ' + m); } };
const eq = (a, e, m) => ok(JSON.stringify(a) === JSON.stringify(e), m + '  expected ' + JSON.stringify(e) + ' got ' + JSON.stringify(a));

// ---------- fakes ----------
const store = new Map();
const localStorage = {
  getItem: (k) => (store.has(k) ? store.get(k) : null),
  setItem: (k, v) => { store.set(k, String(v)); },
  removeItem: (k) => { store.delete(k); },
  key: (i) => [...store.keys()][i] ?? null,
  get length() { return store.size; },
};
const timers = new Map();
let timerSeq = 0;
const def = (name, value) => Object.defineProperty(globalThis, name, { value, configurable: true, writable: true });
def('window', globalThis);
def('localStorage', localStorage);
def('setTimeout', (fn, ms) => { const id = ++timerSeq; timers.set(id, { fn, ms }); return id; });
def('clearTimeout', (id) => { timers.delete(id); });
const shown = [];
class FakeNotification {
  static permission = 'granted';
  constructor(title, opts) { this.title = title; this.opts = opts; this.closed = false; shown.push(this); }
  close() { this.closed = true; if (this.onclose) this.onclose(); }
}
def('Notification', FakeNotification);
let swRegistration = null; // null = no service worker registration (plain Notification path)
def('navigator', {
  locks: { request: async (name, opts, fn) => fn() }, // Web Locks: one process here, so a pass-through is exact
  serviceWorker: { getRegistration: async () => swRegistration, addEventListener() { } },
});

async function fireAllTimers() {
  const all = [...timers.values()];
  timers.clear();
  for (const t of all) await t.fn();
}
const tick = () => new Promise((r) => setImmediate(r));
async function until(cond) { for (let i = 0; i < 200 && !cond(); i++) await tick(); return cond(); }

const tabA = await loadTab('a');
const tabB = await loadTab('b');
const KEY = 'wafra.net.v1';
const state = '{"version":3}';

// ---------- W70: compare-and-swap on revision AND generation ----------
group('W70 storageCas');
let r = await tabA.storageCas(KEY, null, 'g1', state);
eq(r, { status: 'ok', rev: 1 }, 'first-run save creates rev 1');
eq(tabA.storageRead(KEY).gen, 'g1', 'the envelope carries the generation');
eq(tabA.currentLedgerGen(), 'g1', 'currentLedgerGen reads it');
eq((await tabA.storageCas(KEY, 1, 'g2', state)).status, 'conflict', 'same rev, other generation: conflict');
eq(await tabA.storageCas(KEY, 1, 'g1', state), { status: 'ok', rev: 2 }, 'same rev and generation: saved');
// repro: old ledger rev 1 (g1), purge, fresh ledger rev 1 (g2), stale tab saves the old snapshot with expected rev 1
store.clear();
await tabA.storageCas(KEY, null, 'g1', state);
const staleRev = tabB.storageRead(KEY).rev;
localStorage.removeItem(KEY);                                       // Delete all data in tab A
eq(await tabA.storageCas(KEY, null, 'g2', state), { status: 'ok', rev: 1 }, 'fresh ledger saved at rev 1 again');
eq((await tabB.storageCas(KEY, staleRev, 'g1', '{"version":3,"old":true}')).status, 'conflict', 'stale tab with the deleted ledger is refused');
ok(!localStorage.getItem(KEY).includes('"old":true'), 'old data did not come back');
// legacy envelope (written before W70: no "gen")
localStorage.setItem(KEY, '{"wafraStore":1,"rev":3,"savedAt":"2026-01-01T00:00:00Z","state":' + state + '}');
eq(tabA.storageRead(KEY).gen, null, 'legacy envelope: no gen');
eq(tabA.currentLedgerGen(), 'legacy', 'legacy envelope reads as the legacy generation');
eq((await tabA.storageCas(KEY, 3, 'g9', state)).status, 'conflict', 'legacy ledger refuses another generation');
eq(await tabA.storageCas(KEY, 3, 'legacy', state), { status: 'ok', rev: 4 }, 'legacy ledger keeps saving as legacy');
eq(tabA.storageRead(KEY).gen, 'legacy', '... and now stores it explicitly');
eq((await tabA.storageCas(KEY, 4, 'bad"gen', state)).status, 'error', 'a generation that would break the envelope is refused');

// ---------- W72: reminder timers are bound to the ledger generation ----------
group('W72 timers');
store.clear();
await tabA.storageCas(KEY, null, 'g1', state);
const soon = (mins) => {
  const d = new Date(Date.now() + mins * 60000);
  const p = (n) => String(n).padStart(2, '0');
  return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()) + 'T' + p(d.getHours()) + ':' + p(d.getMinutes()) + ':' + p(d.getSeconds());
};
const item = (k) => ({ key: k, fireAt: soon(30), title: 'Reminder', body: 'Pay rent', link: 'wafra://home' });
eq(await tabA.notifSchedule([item('r1')]), 1, 'one reminder armed');
await fireAllTimers();
eq(shown.length, 1, 'same ledger: the reminder is shown');
eq(await tabA.notifSchedule([item('r2')]), 1, 'armed again');
localStorage.removeItem(KEY);                                       // the ledger was deleted (e.g. by another tab)
await tabA.storageCas(KEY, null, 'g2', state);                      // ... and a fresh one saved
await fireAllTimers();
eq(shown.length, 1, 'ledger replaced: the old reminder stays silent');

// ---------- W72: plain notifications are tracked and closed; other tabs are told ----------
group('W72 notifClear');
store.clear(); shown.length = 0; timers.clear();
await tabA.storageCas(KEY, null, 'g1', state);
await tabA.notifSchedule([item('a1')]);
await fireAllTimers();
eq(shown.length, 1, 'tab A showed a plain notification');
await tabB.notifSchedule([item('b1')]);
const bTimers = timers.size;
ok(bTimers === 1, 'tab B armed a timer');
await fireAllTimers();
await tabB.notifSchedule([item('b2')]);                             // tab B: one shown + one pending
eq(shown.length, 2, 'tab B showed a plain notification');
eq(timers.size, 1, 'tab B has a pending timer');
const res = await tabA.notifClear();
eq(res, { ok: true, errors: [] }, 'notifClear reports success');
ok(shown[0].closed, "tab A's own plain notification is closed");
ok(!localStorage.getItem('wafra.notif.v1'), 'the schedule is forgotten');
ok(await until(() => shown[1].closed && timers.size === 0), "tab B heard the BroadcastChannel reset: its notification closed, its timer cleared");

// ---------- W72: service-worker close errors are surfaced, not swallowed ----------
group('W72 service worker');
const swNotes = [{ close() { } }, { close() { const e = new Error('x'); e.name = 'InvalidStateError'; throw e; } }];
swRegistration = { getNotifications: async () => swNotes, showNotification: async () => { } };
const bad = await tabA.notifClear();
eq(bad.ok, false, 'a notification that could not be closed fails the cleanup');
eq(bad.errors, ['sw-close:InvalidStateError'], 'the error is reported to the caller');
swRegistration = { getNotifications: async () => { throw Object.assign(new Error('y'), { name: 'SecurityError' }); } };
eq((await tabA.notifClear()).errors, ['sw:SecurityError'], 'a failing getNotifications is reported');
swRegistration = null;

console.log((failed ? 'FAILED' : 'OK') + ': ' + passed + ' passed, ' + failed + ' failed (wafra-web.js)');
process.exit(failed ? 1 : 0); // BroadcastChannel listeners would keep the event loop alive
