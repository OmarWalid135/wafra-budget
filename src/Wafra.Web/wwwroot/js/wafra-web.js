// Wafra.Web host helpers (ES module, imported by WebPlatformServices / LocalStorageWafraStore).
// Plain web APIs only; every function is defensive and never throws for "unsupported".

// ---------- storage (localStorage) ----------
export function storageGet(key) {
  try { return window.localStorage.getItem(key); } catch (e) { return null; }
}

/** Returns '' on success, or an error name (e.g. 'QuotaExceededError', 'SecurityError'). */
export function storageSet(key, value) {
  try { window.localStorage.setItem(key, value); return ''; }
  catch (e) { return (e && e.name) || 'Error'; }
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
