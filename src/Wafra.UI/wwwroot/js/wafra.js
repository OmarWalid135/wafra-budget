// Wafra.UI: tiny optional JS helpers (ES module, loaded via IJSRuntime "import").
// Everything here is best-effort: the UI works without it, except hardware-keyboard input on the keypad
// and the resume (visibilitychange) hook.

export function setDocument(lang, dir, title) {
  try {
    document.documentElement.lang = lang;
    document.documentElement.dir = dir;
    if (title) document.title = title;
  } catch (e) { /* ignore */ }
}

export function setBodyClass(name, on) {
  try { document.body.classList.toggle(name, !!on); } catch (e) { /* ignore */ }
}

let keyRef = null;
let keyHandler = null;

/** Maps a KeyboardEvent to a keypad key ('0'-'9', '.', '+', '-', '*', '/', 'back', 'clear', '=', 'save') or null. */
function mapKey(e) {
  const k = e.key, code = k && k.length === 1 ? k.charCodeAt(0) : 0;
  if (/^[0-9]$/.test(k)) return k;
  if (code >= 0x0660 && code <= 0x0669) return String(code - 0x0660); // Arabic-Indic digits
  if (code >= 0x06F0 && code <= 0x06F9) return String(code - 0x06F0); // Persian digits
  if (k === '.' || k === ',' || k === '٫' || k === 'Decimal') return '.';
  if (k === '+') return '+';
  if (k === '-' || k === '−') return '-';
  if (k === '*' || k === 'x' || k === 'X' || k === '×') return '*';
  if (k === '/' || k === '÷') return '/';
  if (k === 'Backspace') return 'back';
  if (k === 'Delete' || k === 'c' || k === 'C') return 'clear';
  if (k === '=') return '=';
  if (k === 'Enter') return 'save';
  return null;
}

/**
 * Global keydown listener. state() is read on every key from window.__wafraKeys:
 *   { keypad: bool (the keypad sheet is open), sheet: bool (any sheet is open) }
 * Escape → 'escape' when a sheet is open. Keys typed into inputs/selects are ignored.
 */
export function registerKeys(dotnetRef) {
  unregisterKeys();
  keyRef = dotnetRef;
  window.__wafraKeys = window.__wafraKeys || { keypad: false, sheet: false };
  keyHandler = function (e) {
    const st = window.__wafraKeys || {};
    if (e.key === 'Escape' && st.sheet) { e.preventDefault(); keyRef.invokeMethodAsync('OnKey', 'escape'); return; }
    if (!st.keypad || e.ctrlKey || e.metaKey || e.altKey) return;
    const tag = (e.target && e.target.tagName) || '';
    if (/^(INPUT|TEXTAREA|SELECT)$/.test(tag)) return;
    const m = mapKey(e);
    if (!m) return;
    if (m === 'save' && tag === 'BUTTON') return; // let Enter activate the focused button
    e.preventDefault();
    keyRef.invokeMethodAsync('OnKey', m);
  };
  document.addEventListener('keydown', keyHandler);
}

export function setKeyState(keypad, sheet) {
  window.__wafraKeys = { keypad: !!keypad, sheet: !!sheet };
}

export function unregisterKeys() {
  if (keyHandler) document.removeEventListener('keydown', keyHandler);
  keyHandler = null;
  keyRef = null;
}

let visRef = null;
function onVis() {
  if (document.visibilityState === 'visible' && visRef) visRef.invokeMethodAsync('OnResume');
}
export function registerResume(dotnetRef) {
  visRef = dotnetRef;
  document.removeEventListener('visibilitychange', onVis);
  document.addEventListener('visibilitychange', onVis);
}

export function scrollTop() {
  try { window.scrollTo(0, 0); } catch (e) { /* ignore */ }
}

/** Shake the keypad display (invalid key). */
export function shake(el) {
  try { el.classList.remove('shake'); void el.offsetWidth; el.classList.add('shake'); } catch (e) { /* ignore */ }
}

/** Guided tour: viewport rect of the first element matching selector (scrolled into view), or null. */
export function rectOf(selector) {
  try {
    const el = document.querySelector(selector);
    if (!el) return null;
    el.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    const r = el.getBoundingClientRect();
    if (r.width === 0 && r.height === 0) return null;
    return { x: r.left, y: r.top, w: r.width, h: r.height, vw: window.innerWidth, vh: window.innerHeight };
  } catch (e) { return null; }
}

/**
 * Hardware keyboard for an AmountField (wizard/setup amounts). Listens on the field's wrapper element only, so it
 * never clashes with the QuickAdd keypad. Keys: 0-9, Arabic-Indic/Persian digits, '.', ',', '٫', Backspace,
 * Delete (clear), '-' (sign), Enter (done), Escape (close). Returns a handle for amountKeysOff.
 */
export function amountKeys(el, dotnetRef) {
  if (!el) return;
  amountKeysOff(el);
  const h = function (e) {
    if (e.ctrlKey || e.metaKey || e.altKey) return;
    const tag = (e.target && e.target.tagName) || '';
    if (/^(INPUT|TEXTAREA|SELECT)$/.test(tag)) return;
    let m = null;
    if (e.key === 'Enter') m = 'done';
    else if (e.key === 'Escape') m = 'close';
    else if (e.key === 'Delete') m = 'clear';
    else {
      m = mapKey(e);
      if (m === '-') m = '±';
      if (m && !/^([0-9]|\.|back|±)$/.test(m)) m = null;
    }
    if (!m) return;
    e.preventDefault();
    e.stopPropagation();
    dotnetRef.invokeMethodAsync('OnAmountKey', m);
  };
  el.__wafraAmt = h;
  el.addEventListener('keydown', h);
}

export function amountKeysOff(el) {
  try { if (el && el.__wafraAmt) { el.removeEventListener('keydown', el.__wafraAmt); el.__wafraAmt = null; } } catch (e) { /* ignore */ }
}

export function focusEl(el) {
  try { if (el) el.focus({ preventScroll: true }); } catch (e) { /* ignore */ }
}
