/*
 * Wafra | وفرة: UI controller.
 * - All domain logic goes through window.Core (see SPEC.md "Core API contract" + v2 addendum).
 * - All DOM is built with createElement + textContent (never innerHTML), so user text
 *   (notes, names, imported strings) is always inert.
 * - State lives in localStorage['wafra.v1']; every mutation is persisted with a checked write.
 * ES2019, no dependencies.
 */
(function () {
  'use strict';

  var Core = window.Core;
  var I18N = window.I18N || {};
  var KEY = 'wafra.v1';
  var CURRENCIES = (Core && Core.CURRENCIES) || ['JOD', 'USD', 'EGP', 'SAR', 'AED'];
  var GOAL_ICONS = ['🎯', '💻', '🚗', '🏠', '🕋', '✈️', '💍', '🎓', '🛟', '📱'];
  var WALLET_ICONS = { cash: '💵', bank: '🏦', ewallet: '📱', card: '💳' };
  var ASSET_ICONS = { gold: '🪙', property: '🏠', vehicle: '🚗', other: '💎' };
  var KARATS = [24, 21, 18];
  var MAX_EXPR = 32;

  // ------------------------------------------------------------------ app state
  var state = null;
  var lastRaw = null;          // the exact string we last read/wrote (multi-tab conflict check)
  var recovery = null;         // {raw, key} when stored data could not be read
  var today = Core.todayISO();
  var month = monthStart(today);
  var view = 'home';
  var moreSub = null;
  var filters = { cat: 'all', wallet: 'all', member: 'all' };
  var ob = { step: 0, currency: 'JOD', salary: '', payday: 1, received: true };
  var kp = newKeypadState();
  var openSheetEl = null, lastFocus = null, closeTimer = null;

  // ------------------------------------------------------------------ tiny DOM helpers
  function $(id) { return document.getElementById(id); }
  /** h('div', {class, text, onclick, ...attrs}, ...children): children may be nodes, strings, arrays, null. */
  function h(tag, props) {
    var el = document.createElement(tag);
    if (props) {
      Object.keys(props).forEach(function (k) {
        var v = props[k];
        if (v == null || v === false) return;
        if (k === 'class') el.className = v;
        else if (k === 'text') el.textContent = String(v);
        else if (k === 'css') Object.keys(v).forEach(function (p) { el.style.setProperty(p, String(v[p])); });
        else if (k.slice(0, 2) === 'on' && typeof v === 'function') el.addEventListener(k.slice(2), v);
        else if (k === 'value') el.value = String(v);
        else if (k === 'checked' || k === 'disabled' || k === 'selected' || k === 'hidden' || k === 'open') el[k] = true;
        else el.setAttribute(k, v === true ? '' : String(v));
      });
    }
    for (var i = 2; i < arguments.length; i++) append(el, arguments[i]);
    return el;
  }
  function append(el, c) {
    if (c == null || c === false) return;
    if (Array.isArray(c)) { c.forEach(function (x) { append(el, x); }); return; }
    if (typeof c === 'object' && c.nodeType) el.appendChild(c);
    else el.appendChild(document.createTextNode(String(c)));
  }
  function clear(el) { while (el.firstChild) el.removeChild(el.firstChild); return el; }
  var SVGNS = 'http://www.w3.org/2000/svg';
  var ICON = {
    close: 'M6 6l12 12M18 6 6 18',
    chevPrev: 'M15 5l-7 7 7 7',
    chevNext: 'M9 5l7 7-7 7',
    back: 'M15 5l-7 7 7 7',
    plus: 'M12 5v14M5 12h14',
    trash: 'M5 7h14M10 7V5h4v2M7 7l1 12h8l1-12',
    wa: 'M4 20l1.3-4A8 8 0 1 1 8.5 19L4 20Z',
    globe: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18Zm-9 9h18M12 3c2.5 2.5 3.5 5.5 3.5 9s-1 6.5-3.5 9c-2.5-2.5-3.5-5.5-3.5-9s1-6.5 3.5-9Z'
  };
  function icon(name, cls) {
    var s = document.createElementNS(SVGNS, 'svg');
    s.setAttribute('viewBox', '0 0 24 24');
    s.setAttribute('aria-hidden', 'true');
    s.setAttribute('focusable', 'false');
    if (cls) s.setAttribute('class', cls);
    var p = document.createElementNS(SVGNS, 'path');
    p.setAttribute('d', ICON[name]);
    s.appendChild(p);
    return s;
  }
  function vibrate(p) { try { if (navigator.vibrate) navigator.vibrate(p || 10); } catch (e) { /* unsupported */ } }

  // ------------------------------------------------------------------ i18n
  function lang() { return state && state.settings && state.settings.lang === 'en' ? 'en' : 'ar'; }
  function t(key, vars) {
    var L = I18N[lang()] || {};
    var s = L[key];
    if (s == null && I18N.en) s = I18N.en[key];
    if (s == null) s = key; // visible fallback: shows the missing key
    if (vars) s = String(s).replace(/\{(\w+)\}/g, function (m, k) { return vars[k] != null ? String(vars[k]) : m; });
    return s;
  }
  function locale() { return lang() === 'ar' ? 'ar-JO-u-nu-latn' : 'en-GB-u-nu-latn'; }
  function applyLang() {
    var l = lang();
    document.documentElement.lang = l;
    document.documentElement.dir = l === 'ar' ? 'rtl' : 'ltr';
    document.title = t('app_title');
    Array.prototype.forEach.call(document.querySelectorAll('[data-i18n]'), function (el) { el.textContent = t(el.getAttribute('data-i18n')); });
    Array.prototype.forEach.call(document.querySelectorAll('[data-i18n-aria]'), function (el) { el.setAttribute('aria-label', t(el.getAttribute('data-i18n-aria'))); });
    ['home', 'tx', 'wallets', 'goals', 'more'].forEach(function (v) { var s = $('view-' + v); if (s) s.setAttribute('aria-label', t('tab_' + v)); });
  }

  // ------------------------------------------------------------------ money & dates
  function cur() { return (state && state.settings && state.settings.currency) || 'JOD'; }
  function decimals() { return Core.decimals ? Core.decimals(cur()) : (/^(JOD|KWD|BHD|OMR)$/.test(cur()) ? 3 : 2); }
  var nfCache = {};
  function money(n, signed) {
    var k = lang() + cur() + (signed ? 's' : '');
    var f = nfCache[k];
    if (!f) {
      var d = decimals();
      try {
        f = new Intl.NumberFormat(locale(), { style: 'currency', currency: cur(), minimumFractionDigits: d, maximumFractionDigits: d, signDisplay: signed ? 'exceptZero' : 'auto' });
      } catch (e) {
        f = { format: function (x) { return (signed && x > 0 ? '+' : '') + x.toFixed(d) + ' ' + cur(); } };
      }
      nfCache[k] = f;
    }
    return f.format(Number(n) || 0);
  }
  /** Money as an isolated LTR-safe span. */
  function m(n, signed, cls) { return h('bdi', { class: 'num' + (cls ? ' ' + cls : ''), text: money(n, signed) }); }
  function plainNum(n) { return (Number(n) || 0).toFixed(decimals()).replace(/\.?0+$/, ''); }
  function monthStart(iso) { return iso.slice(0, 8) + '01'; }
  function dateObj(iso) { var p = iso.split('-'); return new Date(+p[0], +p[1] - 1, +p[2]); }
  function fmtDate(iso, opts) {
    if (!iso) return '';
    try { return new Intl.DateTimeFormat(locale(), opts || { day: 'numeric', month: 'short' }).format(dateObj(iso)); } catch (e) { return iso; }
  }
  function fmtMonth(iso) { return fmtDate(iso, { month: 'long', year: 'numeric' }); }
  function dayLabel(iso) {
    if (iso === today) return t('today');
    if (iso === Core.addDays(today, -1)) return t('yesterday');
    return fmtDate(iso, { weekday: 'long', day: 'numeric', month: 'long' });
  }
  function weekdayName(i) { return fmtDate(Core.addDays('2023-01-01', i), { weekday: 'long' }); } // 2023-01-01 = Sunday
  function daysInMonth(iso) { return Number(Core.monthRange(iso).to.slice(8, 10)); }

  // ------------------------------------------------------------------ errors & toasts
  function err(code) { return Core.DomainError ? new Core.DomainError(code) : { code: code }; }
  function errMsg(e) {
    var code = e && e.code;
    if (code && ((I18N[lang()] && I18N[lang()][code]) || (I18N.en && I18N.en[code]))) return t(code);
    if (!code && window.console) console.warn('[wafra]', e);
    return t('err_generic') + (code ? ' (' + code + ')' : '');
  }
  function handleErr(e) {
    vibrate([20, 40, 20]);
    var action = e && e.code === 'err_pro_required' ? { label: t('unlock_pro'), fn: goPro } : null;
    toast(errMsg(e), 'error', action);
  }
  function toast(msg, kind, action) {
    var box = $('toasts');
    while (box.children.length >= 3) box.removeChild(box.firstChild);
    var el = h('div', { class: 'toast' + (kind ? ' toast-' + kind : '') }, h('span', { class: 'toast-msg', text: msg }));
    var done = false, timer;
    function dismiss() {
      clearTimeout(timer);
      el.classList.add('out');
      setTimeout(function () { if (el.parentNode) el.parentNode.removeChild(el); }, 160);
    }
    if (action) {
      el.appendChild(h('button', { type: 'button', class: 'toast-btn', text: action.label, onclick: function () {
        if (done) return; done = true; dismiss(); action.fn();
      } }));
    }
    box.appendChild(el);
    timer = setTimeout(dismiss, action ? 6500 : kind === 'error' ? 5000 : 3000);
  }

  // ------------------------------------------------------------------ storage
  function freshState() {
    var s = Core.defaultState(lang());
    var mg = Core.migrate(s);
    return mg && typeof mg === 'object' ? mg : s;
  }
  function readStore() { try { return localStorage.getItem(KEY); } catch (e) { return null; } }
  function loadState() {
    var raw = readStore();
    lastRaw = raw;
    if (raw == null) { state = Core.defaultState('ar'); migrateInPlace(); return; }
    try {
      var s = JSON.parse(raw);
      if (!s || typeof s !== 'object' || !s.settings) throw new Error('shape');
      state = s;
      migrateInPlace();
    } catch (e) {
      // Never silently reset: keep the damaged copy and let the user restore from a backup.
      var key = KEY + '.corrupt.' + Date.now();
      try { localStorage.setItem(key, raw); } catch (e2) { key = null; }
      recovery = { raw: raw, key: key };
      state = Core.defaultState('ar');
      migrateInPlace();
    }
  }
  function migrateInPlace() {
    var mg = Core.migrate(state);
    if (mg && typeof mg === 'object') state = mg;
    if (!state.settings.members) state.settings.members = [];
  }
  /** Writes state. Returns 'ok' | 'fail' (storage error, in-memory state kept) | 'conflict' (another tab wrote first; reloaded). */
  function persist() {
    var json;
    try { json = JSON.stringify(state); } catch (e) { toast(t('err_storage'), 'error'); return 'fail'; }
    try {
      var onDisk = localStorage.getItem(KEY);
      if (!recovery && onDisk !== null && onDisk !== lastRaw) {
        adoptExternal(onDisk);
        toast(t('err_conflict'), 'error');
        return 'conflict';
      }
      localStorage.setItem(KEY, json);
      lastRaw = json;
      recovery = null;
      return 'ok';
    } catch (e) {
      toast(t('err_storage'), 'error', { label: t('retry'), fn: function () { if (persist() === 'ok') toast(t('saved')); } });
      return 'fail';
    }
  }
  /** Loads a state string written by another tab. Returns true on success. */
  function adoptExternal(raw) {
    try {
      var s = JSON.parse(raw);
      if (!s || !s.settings) return false;
      state = s;
      migrateInPlace();
      lastRaw = raw;
      nfCache = {};
      applyLang();
      render();
      if (kp.open) renderKeypad();
      return true;
    } catch (e) { return false; }
  }
  /** Runs an action that mutates state (not a sheet form): persist, re-render, toast. */
  function act(fn, okMsg, undo) {
    var v;
    try { v = fn(); } catch (e) { handleErr(e); return null; }
    var st = persist();
    render();
    if (st === 'ok' && okMsg) toast(okMsg, null, undo);
    return st === 'ok' ? { value: v } : null;
  }
  /** Runs fn on a deep copy; only swaps it in if fn succeeds (validate the whole import first). */
  function onCopy(fn) {
    var draft = JSON.parse(JSON.stringify(state));
    var res;
    try { res = fn(draft); } catch (e) { handleErr(e); return null; } // original state untouched
    var before = state;
    state = draft;
    var st = persist();
    if (st === 'fail') { state = before; render(); return null; } // nothing half-applied
    if (st === 'conflict') return null;
    return { value: res };
  }

  // ------------------------------------------------------------------ lookups
  function cat(id) { return Core.getCategory ? Core.getCategory(state, id) : find(state.categories, id); }
  function find(arr, id) { arr = arr || []; for (var i = 0; i < arr.length; i++) if (arr[i].id === id) return arr[i]; return null; }
  function catName(c) { if (!c) return t('unknown'); return Core.categoryName ? Core.categoryName(state, c.id, lang()) : (typeof c.name === 'string' ? c.name : (c.name[lang()] || c.name.en || '')); }
  function activeCats(type) { return state.categories.filter(function (c) { return c.type === type && !c.archived; }); }
  function wallets() { return (state.wallets || []).filter(function (w) { return !w.archived; }); }
  function wallet(id) { return find(state.wallets, id); }
  function walletName(id) { var w = wallet(id); return w ? w.name : t('unknown'); }
  function members() { return (state.settings.members || []); }
  function memberName(id) { var x = find(members(), id); return x ? x.name : ''; }
  function isPro() { try { return Core.isPro(state); } catch (e) { return false; } }
  function safe(fn, fallback) { try { var v = fn(); return v == null ? fallback : v; } catch (e) { return fallback; } }
  function has(name) { return typeof Core[name] === 'function'; }
  function defaultWalletId() {
    var w = wallet(state.settings.lastWalletId);
    if (w && !w.archived) return w.id;
    var ws = wallets();
    return ws.length ? ws[0].id : undefined;
  }
  function currentMemberId() {
    var id = state.settings.currentMemberId;
    if (find(members(), id)) return id;
    return members().length ? members()[0].id : undefined;
  }
  function monthTx() {
    var r = Core.monthRange(month);
    return state.tx.filter(function (x) { return x.date >= r.from && x.date <= r.to; });
  }
  function txSort(a, b) {
    if (a.date !== b.date) return a.date < b.date ? 1 : -1;
    var ca = a.created || '', cb = b.created || '';
    return ca < cb ? 1 : ca > cb ? -1 : 0;
  }

  // ------------------------------------------------------------------ sheets
  function openSheet(el) {
    if (openSheetEl && openSheetEl !== el) hideSheetNow(openSheetEl);
    clearTimeout(closeTimer);
    if (!openSheetEl) lastFocus = document.activeElement;
    openSheetEl = el;
    el.hidden = false;
    $('backdrop').hidden = false;
    document.body.classList.add('sheet-open');
    // force layout so the transition runs
    void el.offsetHeight;
    el.classList.add('open');
    $('backdrop').classList.add('open');
  }
  function hideSheetNow(el) { el.classList.remove('open'); el.hidden = true; if (el === $('sheet-add')) kp.open = false; }
  function closeSheet() {
    if (!openSheetEl) return;
    var el = openSheetEl;
    openSheetEl = null;
    if (el === $('sheet-add')) kp.open = false;
    el.classList.remove('open');
    $('backdrop').classList.remove('open');
    document.body.classList.remove('sheet-open');
    closeTimer = setTimeout(function () { el.hidden = true; $('backdrop').hidden = true; }, 160);
    if (lastFocus && lastFocus.focus && document.body.contains(lastFocus)) { try { lastFocus.focus({ preventScroll: true }); } catch (e) { /* ignore */ } }
  }
  function sheetHead(title, extra) {
    return h('div', { class: 'sheet-head' },
      h('span', { class: 'sheet-handle', 'aria-hidden': 'true' }),
      h('h2', { id: 'sheet-title', class: 'sheet-title', text: title }),
      extra || null,
      h('button', { type: 'button', class: 'icon-btn', 'aria-label': t('close'), onclick: closeSheet }, icon('close')));
  }
  /** Generic form sheet. onSubmit(form) mutates state via Core and returns {msg, undo, after}. */
  function formSheet(title, body, onSubmit, opts) {
    opts = opts || {};
    var form = h('form', { class: 'sheet-form', novalidate: true },
      sheetHead(title),
      h('div', { class: 'sheet-body' }, body),
      h('div', { class: 'sheet-actions' }, opts.extra || null,
        h('button', { type: 'submit', class: 'btn primary block', text: opts.submit || t('save') })));
    bindSubmit(form, onSubmit, true);
    var sh = clear($('sheet'));
    sh.appendChild(form);
    openSheet(sh);
    var first = form.querySelector('input:not([type=radio]):not([type=checkbox]):not([type=hidden]), select');
    if (first && !opts.noFocus) setTimeout(function () { try { first.focus({ preventScroll: true }); } catch (e) { /* ignore */ } }, 30);
    return form;
  }
  /**
   * Double-submit-safe form handler. The Save button is disabled while processing; on success it
   * stays disabled until the sheet closes. If storage fails, the in-memory change is kept and the
   * next submit only retries the write (so it can't post twice).
   */
  function bindSubmit(form, onSubmit, inSheet) {
    form.addEventListener('submit', function (e) {
      e.preventDefault();
      if (form.getAttribute('data-busy') === '1') return;
      var btn = form.querySelector('[type=submit]');
      form.setAttribute('data-busy', '1');
      if (btn) btn.disabled = true;
      var done = false;
      try {
        var res = form._committed ? form._res : (onSubmit(form) || {});
        form._res = res;
        form._committed = true;
        var st = persist();
        if (st === 'ok') {
          done = true;
          if (inSheet) closeSheet();
          render();
          if (res.msg) toast(res.msg, res.kind, res.undo);
          if (res.after) res.after();
        } else if (st === 'conflict') {
          form._committed = false; // state was reloaded; the change must be applied again
        }
      } catch (err2) {
        handleErr(err2);
      }
      if (!done) { form.removeAttribute('data-busy'); if (btn) btn.disabled = false; }
    });
  }
  /** Two-tap confirm button (no confirm()). */
  function confirmBtn(label, cls, onConfirm) {
    var armed = false, timer;
    var b = h('button', { type: 'button', class: 'btn ' + (cls || 'ghost'), text: label });
    b.addEventListener('click', function () {
      if (!armed) {
        armed = true; b.textContent = t('tap_again'); b.classList.add('armed');
        timer = setTimeout(function () { armed = false; b.textContent = label; b.classList.remove('armed'); }, 3000);
        return;
      }
      clearTimeout(timer);
      onConfirm();
    });
    return b;
  }

  // ------------------------------------------------------------------ form field helpers
  function field(label, control, hint) {
    return h('label', { class: 'field' }, h('span', { class: 'field-label', text: label }), control, hint ? h('span', { class: 'field-hint', text: hint }) : null);
  }
  function textInput(name, value, attrs) {
    return h('input', Object.assign({ type: 'text', name: name, value: value || '', autocomplete: 'off', maxlength: 80 }, attrs || {}));
  }
  function amountInput(name, value, attrs) {
    return h('input', Object.assign({ type: 'text', name: name, inputmode: 'decimal', dir: 'ltr', class: 'amount-input', autocomplete: 'off',
      enterkeyhint: 'done', placeholder: (0).toFixed(decimals()), value: value == null || value === '' ? '' : plainNum(value) }, attrs || {}));
  }
  function dateInput(name, value, attrs) { return h('input', Object.assign({ type: 'date', name: name, value: value || '' }, attrs || {})); }
  function select(name, options, selected, attrs) {
    return h('select', Object.assign({ name: name }, attrs || {}), options.map(function (o) {
      return h('option', { value: o.value, selected: String(o.value) === String(selected), text: o.label });
    }));
  }
  function seg(name, options, selected, onchange) {
    return h('div', { class: 'seg', role: 'radiogroup' }, options.map(function (o) {
      return h('label', { class: 'seg-opt' },
        h('input', { type: 'radio', name: name, value: o.value, checked: o.value === selected, onchange: onchange || null }),
        h('span', { text: o.label }));
    }));
  }
  function walletOptions(includeNone) {
    var o = wallets().map(function (w) { return { value: w.id, label: (w.icon || WALLET_ICONS[w.kind] || '👛') + ' ' + w.name }; });
    if (includeNone) o.unshift({ value: '', label: t('no_wallet') });
    return o;
  }
  function val(form, name) { var el = form.elements[name]; if (!el) return ''; return el.value != null ? String(el.value).trim() : ''; }
  function radioVal(form, name) { var el = form.querySelector('input[name="' + name + '"]:checked'); return el ? el.value : ''; }
  /** Parses a user amount with Core.parseAmount (Arabic digits, ٫). Throws err_amount when invalid. */
  function readAmount(raw, opts) {
    opts = opts || {};
    var s = String(raw == null ? '' : raw).trim();
    if (s === '' && opts.optional) return null;
    var n = Core.parseAmount(s, cur()); // throws err_amount (Arabic digits and ٫ accepted, excess precision rejected)
    if (!isFinite(n) || n < 0 || (n === 0 && !opts.allowZero)) throw err('err_amount');
    return n;
  }

  // ------------------------------------------------------------------ rendering: shared bits
  function pageHead(title, right) {
    return h('header', { class: 'page-head' }, h('h1', { class: 'page-title', text: title }), right || null);
  }
  function monthNav() {
    var isCur = month === monthStart(today);
    return h('div', { class: 'month-nav' },
      h('button', { type: 'button', class: 'icon-btn', 'aria-label': t('prev_month'), onclick: function () { month = Core.addMonths(month, -1); render(); } }, icon('chevPrev', 'flip-rtl')),
      h('button', { type: 'button', class: 'month-title', 'aria-live': 'polite', title: isCur ? null : t('back_to_this_month'),
        onclick: function () { if (!isCur) { month = monthStart(today); render(); } } },
        fmtMonth(month), isCur ? null : h('span', { class: 'month-today', text: t('this_month') })),
      h('button', { type: 'button', class: 'icon-btn', 'aria-label': t('next_month'), onclick: function () { month = Core.addMonths(month, 1); render(); } }, icon('chevNext', 'flip-rtl')));
  }
  function sectionHead(title, action) {
    return h('div', { class: 'section-head' }, h('h2', { class: 'section-title', text: title }), action || null);
  }
  function linkBtn(label, fn) { return h('button', { type: 'button', class: 'link-btn', text: label, onclick: fn }); }
  function emptyState(emoji, msg, btnLabel, fn) {
    return h('div', { class: 'card empty' }, h('div', { class: 'empty-emoji', 'aria-hidden': 'true', text: emoji }), h('p', { text: msg }),
      btnLabel ? h('button', { type: 'button', class: 'btn primary', text: btnLabel, onclick: fn }) : null);
  }
  function catIcon(emoji, cls) { return h('span', { class: 'cat-ico' + (cls ? ' ' + cls : ''), 'aria-hidden': 'true', text: emoji || '📦' }); }
  function bar(pct, cls, label) {
    var p = Math.max(0, Math.min(100, Number(pct) || 0));
    return h('div', { class: 'bar ' + (cls || ''), role: 'progressbar', 'aria-valuemin': 0, 'aria-valuemax': 100, 'aria-valuenow': Math.round(p), 'aria-label': label || null },
      h('span', { css: { width: p.toFixed(1) + '%' } }));
  }
  function txRow(x, showDate) {
    var isTransfer = x.type === 'transfer';
    var c = isTransfer ? null : cat(x.catId);
    var title = isTransfer ? t('transfer_from_to', { from: walletName(x.walletId), to: walletName(x.toWalletId) }) : catName(c);
    var subs = [];
    if (x.note) subs.push(x.note);
    if (showDate) subs.push(fmtDate(x.date));
    if (!isTransfer && state.wallets && state.wallets.length > 1 && x.walletId) subs.push(walletName(x.walletId));
    if (members().length > 1 && x.memberId) subs.push(memberName(x.memberId));
    if (x.recurringId) subs.push(t('auto_tag'));
    return h('button', { type: 'button', class: 'tx-row' + (isTransfer ? ' is-transfer' : ''), onclick: function () { openKeypad(x); } },
      catIcon(isTransfer ? '🔁' : (c && c.icon)),
      h('span', { class: 'tx-main' }, h('span', { class: 'tx-title', text: title }), subs.length ? h('span', { class: 'tx-sub', text: subs.join(' · ') }) : null),
      isTransfer ? m(x.amount, false, 'tx-amt') : m(x.type === 'income' ? x.amount : -x.amount, true, 'tx-amt ' + (x.type === 'income' ? 'pos' : 'neg')));
  }

  // ------------------------------------------------------------------ render dispatcher
  function render() {
    try {
      if (recovery) { renderRecovery(); return; }
      if (!state.settings.onboarded) { renderOnboarding(); return; }
      $('onboarding').hidden = true;
      document.body.classList.remove('ob-on');
      ['home', 'tx', 'wallets', 'goals', 'more'].forEach(function (v) { $('view-' + v).hidden = v !== view; });
      Array.prototype.forEach.call(document.querySelectorAll('.tab'), function (b) {
        if (b.getAttribute('data-tab') === view) b.setAttribute('aria-current', 'page'); else b.removeAttribute('aria-current');
      });
      var target = clear($('view-' + view));
      var builders = { home: viewHome, tx: viewTx, wallets: viewWallets, goals: viewGoals, more: viewMore };
      append(target, builders[view]());
    } catch (e) {
      if (window.console) console.warn('[wafra] render', e);
      var tgt = clear($('view-' + view));
      tgt.hidden = false;
      tgt.appendChild(h('div', { class: 'card empty' }, h('p', { text: t('err_render') })));
    }
  }
  function setView(v) {
    if (v === view && v === 'more') moreSub = null;
    view = v;
    render();
    window.scrollTo(0, 0);
  }

  // ------------------------------------------------------------------ Home
  function viewHome() {
    var isCur = month === monthStart(today);
    var sum = Core.monthSummary(state, month);
    var out = [];
    out.push(pageHead(t('app_name'), h('button', { type: 'button', class: 'chip lang-chip', 'aria-label': t('switch_language'), onclick: toggleLang }, icon('globe'), lang() === 'ar' ? 'EN' : 'ع')));

    // 1. Today briefing (current month only)
    if (isCur && has('todayBriefing')) {
      var items = safe(function () { return Core.todayBriefing(state, today, lang()); }, []).slice(0, 5);
      if (items.length) {
        out.push(h('section', { class: 'card briefing', 'aria-labelledby': 'brief-h' },
          h('h2', { id: 'brief-h', class: 'section-title', text: t('today_briefing') }),
          h('ul', { class: 'brief-list' }, items.map(briefItem))));
      }
    }
    // 2. Net worth chip
    if (has('netWorth')) {
      var nw = safe(function () { return Core.netWorth(state, today); }, null);
      if (nw) {
        out.push(h('button', { type: 'button', class: 'nw-chip', onclick: function () { setView('wallets'); } },
          h('span', { text: t('net_worth') }), m(nw.total, false, nw.total < 0 ? 'neg' : ''), icon('chevNext', 'flip-rtl')));
      }
    }
    out.push(monthNav());
    // 3. Safe to spend
    var daysLeft = daysInMonth(month) - Number(today.slice(8, 10)) + 1;
    if (isCur) {
      var safeAmt = Core.safeToSpendToday(state, today);
      out.push(h('section', { class: 'hero' },
        h('p', { class: 'hero-label', text: t('safe_today') }),
        h('p', { class: 'hero-amount' }, m(safeAmt)),
        h('p', { class: 'hero-sub', text: sum.totalBudget > 0 ? t('safe_sub_budget', { left: money(sum.budgetLeft), days: daysLeft }) : t('safe_sub_income', { days: daysLeft }) })));
    } else {
      out.push(h('section', { class: 'hero muted-hero' },
        h('p', { class: 'hero-label', text: t('month_net') }),
        h('p', { class: 'hero-amount' }, m(sum.net, true)),
        sum.totalBudget > 0 ? h('p', { class: 'hero-sub', text: t('budget_left_x', { x: money(sum.budgetLeft) }) }) : null));
    }
    // 4. Month cards
    out.push(h('div', { class: 'stats' },
      stat(t('income'), m(sum.income), 'pos'), stat(t('expenses'), m(sum.expense), 'neg'), stat(t('net'), m(sum.net, true), sum.net < 0 ? 'neg' : 'pos')));
    // 5. Daily vs monthly
    if (sum.daily && sum.monthly) {
      var d = Number(sum.daily.spent) || 0, mo = Number(sum.monthly.spent) || 0, tot = d + mo;
      if (tot > 0) {
        var dp = d / tot * 100;
        out.push(sectionHead(t('daily_vs_monthly')));
        out.push(h('div', { class: 'card split' },
          h('div', { class: 'split-bar', role: 'img', 'aria-label': t('daily_vs_monthly_aria', { d: Math.round(dp), m: 100 - Math.round(dp) }) },
            h('span', { class: 'split-daily', css: { width: dp.toFixed(1) + '%' } }), h('span', { class: 'split-monthly', css: { width: (100 - dp).toFixed(1) + '%' } })),
          h('div', { class: 'split-legend' },
            h('span', null, h('i', { class: 'dot dot-daily' }), t('daily_spend'), ' ', m(d)),
            h('span', null, h('i', { class: 'dot dot-monthly' }), t('monthly_spend'), ' ', m(mo))),
          h('p', { class: 'muted small', text: t('daily_hint', { x: money(d / Math.max(1, isCur ? Number(today.slice(8, 10)) : daysInMonth(month))) }) })));
      }
    }
    // 6. Budget bars
    var rows = (sum.byCategory || []).filter(function (r) { return r.budget > 0; })
      .map(function (r) { return { catId: r.catId, spent: r.spent, budget: r.budget, p: r.spent / r.budget * 100 }; })
      .sort(function (a, b) { return b.p - a.p; }).slice(0, 5);
    out.push(sectionHead(t('budgets'), linkBtn(rows.length ? t('edit') : t('set_budgets'), function () { goMore('budgets'); })));
    if (rows.length) out.push(h('div', { class: 'card list' }, rows.map(budgetRow)));
    else out.push(emptyState('📊', t('no_budgets_hint'), t('set_budgets'), function () { goMore('budgets'); }));
    // 7. Recent
    var txs = monthTx().sort(txSort).slice(0, 5);
    out.push(sectionHead(t('recent'), txs.length ? linkBtn(t('see_all'), function () { setView('tx'); }) : null));
    if (txs.length) out.push(h('div', { class: 'card list' }, txs.map(function (x) { return txRow(x, true); })));
    else out.push(emptyState('🧾', t('no_tx_month'), t('add_first'), function () { openKeypad(); }));
    return out;
  }
  function stat(label, valueNode, cls) {
    return h('div', { class: 'stat ' + (cls || '') }, h('span', { class: 'stat-label', text: label }), h('span', { class: 'stat-value' }, valueNode));
  }
  function budgetRow(r) {
    var c = cat(r.catId);
    var cls = r.p > 100 ? 'over' : r.p >= 80 ? 'warn' : 'ok';
    return h('div', { class: 'budget-row' },
      h('div', { class: 'budget-top' }, catIcon(c && c.icon), h('span', { class: 'budget-name', text: catName(c) }),
        h('span', { class: 'budget-amt' }, m(r.spent), h('span', { class: 'muted', text: ' / ' }), m(r.budget, false, 'muted'))),
      bar(r.p, cls, catName(c) + ' ' + Math.round(r.p) + '%'),
      r.p > 100 ? h('p', { class: 'over-note', text: t('over_by', { x: money(r.spent - r.budget) }) }) : null);
  }
  /** Formats briefing params: money for amount-like keys, dates for date-like keys, names for ids. */
  function briefParams(p) {
    var out = {};
    Object.keys(p || {}).forEach(function (k) {
      var v = p[k];
      if (typeof v === 'number' && /amount|total|left|safe|spent|budget|value|need|outstanding|remaining|saved|target|expected|over/i.test(k)) out[k] = money(v);
      else if (typeof v === 'number' && /pct|percent/i.test(k)) out[k] = Math.round(v);
      else if (k === 'days' && typeof v === 'number') out[k] = Math.abs(v);
      else if (typeof v === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(v)) out[k] = fmtDate(v);
      else if (Array.isArray(v)) out[k] = v.join(lang() === 'ar' ? '، ' : ', ');
      else if (v && typeof v === 'object' && (v.en || v.ar)) out[k] = v[lang()] || v.en || v.ar;
      else out[k] = v;
    });
    if (p && p.catId && out.cat == null) out.cat = catName(cat(p.catId));
    if (p && p.goalId && out.goal == null) { var g = find(state.goals, p.goalId); if (g) out.goal = g.name; }
    if (p && p.debtId && out.person == null) { var d = find(state.debts, p.debtId); if (d) out.person = d.person; }
    return out;
  }
  function briefItem(it) {
    var emoji = { safe: '💚', bill: '🧾', debt: '🤝', budget: '⚠️', goal: '🎯', posted: '🔁' }[it.kind] || '•';
    var go = { bill: function () { goMore('recurring'); }, debt: function () { setView('wallets'); }, goal: function () { setView('goals'); },
      posted: function () { setView('tx'); }, budget: function () { goMore('budgets'); } }[it.kind];
    var body = [h('span', { class: 'brief-ico', 'aria-hidden': 'true', text: emoji }), h('span', { class: 'brief-text', text: t(it.titleKey, briefParams(it.params)) })];
    return h('li', { class: 'brief-item sev-' + (it.severity || 'low') },
      go ? h('button', { type: 'button', class: 'brief-btn', onclick: go }, body) : h('div', { class: 'brief-btn' }, body));
  }

  // ------------------------------------------------------------------ Transactions
  function viewTx() {
    var list = monthTx().filter(function (x) {
      if (filters.cat !== 'all' && x.catId !== filters.cat) return false;
      if (filters.wallet !== 'all' && x.walletId !== filters.wallet && x.toWalletId !== filters.wallet) return false;
      if (filters.member !== 'all' && x.memberId !== filters.member) return false;
      return true;
    }).sort(txSort);
    var out = [pageHead(t('transactions')), monthNav()];
    var catOpts = [{ value: 'all', label: t('all_categories') }].concat(
      activeCats('expense').concat(activeCats('income')).map(function (c) { return { value: c.id, label: (c.icon || '') + ' ' + catName(c) }; }));
    var fl = h('div', { class: 'filters' },
      h('label', { class: 'filter' }, h('span', { class: 'sr-only', text: t('filter_category') }),
        select('f-cat', catOpts, filters.cat, { onchange: function (e) { filters.cat = e.target.value; render(); } })));
    if (wallets().length > 1) {
      fl.appendChild(h('label', { class: 'filter' }, h('span', { class: 'sr-only', text: t('filter_wallet') }),
        select('f-wallet', [{ value: 'all', label: t('all_wallets') }].concat(walletOptions(false)), filters.wallet, { onchange: function (e) { filters.wallet = e.target.value; render(); } })));
    }
    if (members().length > 1) {
      fl.appendChild(h('label', { class: 'filter' }, h('span', { class: 'sr-only', text: t('filter_member') }),
        select('f-member', [{ value: 'all', label: t('all_members') }].concat(members().map(function (x) { return { value: x.id, label: x.name }; })), filters.member,
          { onchange: function (e) { filters.member = e.target.value; render(); } })));
    }
    out.push(fl);
    if (!list.length) {
      out.push(emptyState('🔍', t('no_tx_filter'), t('add_transaction'), function () { openKeypad(); }));
      return out;
    }
    var inc = 0, exp = 0;
    list.forEach(function (x) { if (x.type === 'income') inc += x.amount; else if (x.type === 'expense') exp += x.amount; });
    out.push(h('p', { class: 'list-summary' }, t('n_transactions', { n: list.length }), ' · ', m(inc, false, 'pos'), ' · ', m(-exp, true, 'neg')));
    var groups = [], byDate = {};
    list.forEach(function (x) { if (!byDate[x.date]) { byDate[x.date] = []; groups.push(x.date); } byDate[x.date].push(x); });
    groups.forEach(function (d) {
      var net = 0;
      byDate[d].forEach(function (x) { if (x.type === 'income') net += x.amount; else if (x.type === 'expense') net -= x.amount; });
      out.push(h('div', { class: 'day-group' },
        h('div', { class: 'day-head' }, h('span', { text: dayLabel(d) }), m(Core.round(net, cur()), true, 'muted')),
        h('div', { class: 'card list' }, byDate[d].map(function (x) { return txRow(x, false); }))));
    });
    return out;
  }

  // ------------------------------------------------------------------ Wallets tab
  function viewWallets() {
    var out = [pageHead(t('tab_wallets'))];
    // Net worth breakdown
    var nw = has('netWorth') ? safe(function () { return Core.netWorth(state, today); }, null) : null;
    if (nw) {
      out.push(h('section', { class: 'hero nw-hero' },
        h('p', { class: 'hero-label', text: t('net_worth') }), h('p', { class: 'hero-amount' }, m(nw.total)),
        h('dl', { class: 'nw-grid' },
          nwRow(t('nw_wallets'), nw.wallets, 1), nwRow(t('nw_assets'), nw.assets, 1), nwRow(t('nw_goals'), nw.goals, 1),
          nwRow(t('nw_receivables'), nw.receivables, 1), nwRow(t('nw_payables'), nw.payables, -1), nwRow(t('nw_loans'), nw.loans, -1))));
    }
    // Wallets
    out.push(sectionHead(t('wallets'), h('div', { class: 'head-actions' },
      wallets().length > 1 ? linkBtn(t('transfer'), function () { openKeypad(null, 'transfer'); }) : null,
      linkBtn('+ ' + t('add_wallet'), function () { walletSheet(); }))));
    var ws = wallets();
    if (ws.length) {
      out.push(h('div', { class: 'card list' }, ws.map(function (w) {
        var bal = has('walletBalance') ? safe(function () { return Core.walletBalance(state, w.id, today); }, 0) : 0;
        return h('button', { type: 'button', class: 'tx-row', onclick: function () { walletSheet(w); } },
          catIcon(w.icon || WALLET_ICONS[w.kind]),
          h('span', { class: 'tx-main' }, h('span', { class: 'tx-title', text: w.name }), h('span', { class: 'tx-sub', text: t('wkind_' + (w.kind || 'cash')) })),
          m(bal, false, 'tx-amt' + (bal < 0 ? ' neg' : '')));
      })));
    } else out.push(emptyState('👛', t('no_wallets'), t('add_wallet'), function () { walletSheet(); }));

    // Debts
    out.push(sectionHead(t('debts'), linkBtn('+ ' + t('add_debt'), function () { debtSheet(); })));
    var ds = has('debtsSummary') ? safe(function () { return Core.debtsSummary(state); }, null) : null;
    if (ds) {
      out.push(h('div', { class: 'stats two' }, stat(t('owed_to_me'), m(ds.owedToMe), 'pos'), stat(t('i_owe'), m(ds.iOwe), 'neg')));
    }
    var openDebts = (state.debts || []).filter(function (d) { return !d.closed; })
      .sort(function (a, b) { return (a.dueDate || '9999') < (b.dueDate || '9999') ? -1 : 1; });
    if (openDebts.length) out.push(h('div', { class: 'card list' }, openDebts.map(debtRow)));
    else out.push(h('p', { class: 'muted pad', text: t('no_debts') }));

    // Loans
    out.push(sectionHead(t('loans'), linkBtn('+ ' + t('add_loan'), function () { loanSheet(); })));
    var loans = state.loans || [];
    if (loans.length) out.push(h('div', { class: 'card list' }, loans.map(loanRow)));
    else out.push(h('p', { class: 'muted pad', text: t('no_loans') }));

    // Assets
    out.push(sectionHead(t('assets'), linkBtn('+ ' + t('add_asset'), function () { assetSheet(); })));
    var gp = state.settings.goldPrices || {};
    out.push(h('div', { class: 'card gold' },
      h('div', { class: 'gold-head' }, h('span', { class: 'gold-title', text: '🪙 ' + t('gold_prices') }),
        h('button', { type: 'button', class: 'btn small ghost', text: t('update_prices'), onclick: goldSheet })),
      h('div', { class: 'gold-grid' }, KARATS.map(function (k) {
        return h('div', { class: 'gold-cell' }, h('span', { class: 'muted small', text: t('karat_x', { k: k }) }), gp[k] ? m(gp[k]) : h('span', { class: 'muted', text: '—' }));
      })),
      h('p', { class: 'muted small', text: state.settings.goldPricesUpdated ? t('gold_updated', { d: fmtDate(state.settings.goldPricesUpdated, { day: 'numeric', month: 'short', year: 'numeric' }) }) : t('gold_never') })));
    var assets = state.assets || [];
    if (assets.length) {
      out.push(h('div', { class: 'card list' }, assets.map(function (a) {
        var v = has('assetValue') ? safe(function () { return Core.assetValue(state, a); }, 0) : (a.value || 0);
        var sub = a.kind === 'gold' ? t('gold_detail', { g: a.grams, k: a.karat }) : t('akind_' + a.kind);
        return h('button', { type: 'button', class: 'tx-row', onclick: function () { assetSheet(a); } },
          catIcon(ASSET_ICONS[a.kind]), h('span', { class: 'tx-main' }, h('span', { class: 'tx-title', text: a.name }), h('span', { class: 'tx-sub', text: sub })),
          m(v, false, 'tx-amt'));
      })));
    } else out.push(h('p', { class: 'muted pad', text: t('no_assets') }));
    return out;
  }
  function nwRow(label, v, sign) {
    return h('div', { class: 'nw-row' }, h('dt', { text: label }), h('dd', null, m(sign < 0 ? -(Number(v) || 0) : (Number(v) || 0), sign < 0)));
  }
  function debtRow(d) {
    var out = has('debtOutstanding') ? safe(function () { return Core.debtOutstanding(state, d.id); }, d.amount) : d.amount;
    var overdue = d.dueDate && d.dueDate < today;
    var lent = d.direction === 'lent';
    var subs = [lent ? t('owes_me') : t('i_owe_them')];
    if (d.dueDate) subs.push(overdue ? t('overdue_since', { d: fmtDate(d.dueDate) }) : t('due_on', { d: fmtDate(d.dueDate) }));
    if (d.note) subs.push(d.note);
    var actions = h('div', { class: 'row-actions' },
      h('button', { type: 'button', class: 'btn small primary', text: lent ? t('record_payment_in') : t('pay'), onclick: function () { payDebtSheet(d, out); } }));
    if (has('whatsAppReminder')) {
      var url = safe(function () { return Core.whatsAppReminder(state, d.id, lang()); }, '');
      if (/^https:\/\/wa\.me\//.test(url)) {
        actions.appendChild(h('a', { class: 'btn small wa', href: url, target: '_blank', rel: 'noopener noreferrer' }, icon('wa'), t('remind_whatsapp')));
      }
    }
    actions.appendChild(confirmBtn(t('delete'), 'ghost small danger-txt', function () { act(function () { return Core.deleteDebt(state, d.id); }, t('deleted')); }));
    return h('div', { class: 'debt-row' + (overdue ? ' overdue' : '') },
      h('div', { class: 'debt-top' }, catIcon(lent ? '🤝' : '🧾'),
        h('span', { class: 'tx-main' }, h('span', { class: 'tx-title', text: d.person }), h('span', { class: 'tx-sub', text: subs.join(' · ') })),
        m(out, false, 'tx-amt ' + (lent ? 'pos' : 'neg'))),
      overdue ? h('span', { class: 'badge danger', text: t('overdue') }) : null,
      actions);
  }
  function loanRow(l) {
    var rec = find(state.recurring, l.recurringId);
    var remaining = has('loanRemaining') ? safe(function () { return Core.loanRemaining(state, l.id); }, 0) : 0;
    var left = rec && rec.remainingCount != null ? rec.remainingCount : (l.monthlyPayment > 0 ? Math.round(remaining / l.monthlyPayment) : 0);
    var paid = Math.max(0, (l.totalMonths || 0) - left);
    var pct = l.totalMonths ? paid / l.totalMonths * 100 : 0;
    return h('div', { class: 'budget-row' },
      h('div', { class: 'budget-top' }, catIcon('🏦'),
        h('span', { class: 'budget-name' }, l.name, l.lender ? h('span', { class: 'muted small', text: ' · ' + l.lender }) : null),
        h('span', { class: 'budget-amt' }, m(remaining))),
      bar(pct, 'ok', l.name),
      h('p', { class: 'muted small' }, t('installments_left', { n: left, total: l.totalMonths || 0 }), ' · ', m(l.monthlyPayment), ' ', t('per_month'),
        rec && rec.nextDate && rec.active !== false ? ' · ' + t('next_on', { d: fmtDate(rec.nextDate) }) : ''),
      h('div', { class: 'row-actions' }, confirmBtn(t('delete'), 'ghost small danger-txt', function () {
        act(function () { return Core.deleteLoan(state, l.id); }, t('deleted'));
      })));
  }

  // ------------------------------------------------------------------ Goals tab
  function viewGoals() {
    var goals = state.goals.filter(function (g) { return !g.archived; });
    var out = [pageHead(t('tab_goals'), h('button', { type: 'button', class: 'btn small primary', onclick: function () { goalSheet(); } }, '+ ', t('new_goal')))];
    if (!goals.length) out.push(emptyState('🎯', t('no_goals'), t('new_goal'), function () { goalSheet(); }));
    goals.forEach(function (g) { out.push(goalCard(g)); });
    if (!isPro()) out.push(h('p', { class: 'muted small pad', text: t('free_goals_note', { n: Core.limits.freeGoals }) }));
    return out;
  }
  function goalCard(g) {
    var p = Core.goalProgress(state, g.id, today);
    var pct = p.target > 0 ? Math.min(100, p.saved / p.target * 100) : 0;
    var status = p.status || (p.remaining <= 0 ? 'done' : g.deadline ? null : 'no_deadline');
    var meta = [];
    meta.push(metaRow(t('remaining'), m(p.remaining)));
    if (p.expectedByNow != null && status !== 'done' && g.deadline) meta.push(metaRow(t('expected_by_now'), m(p.expectedByNow)));
    if (g.deadline) {
      meta.push(metaRow(t('deadline'), h('span', { text: fmtDate(g.deadline, { day: 'numeric', month: 'short', year: 'numeric' }) })));
      if (p.remaining > 0) meta.push(metaRow(t('monthly_needed'), p.monthsLeft === 0 ? h('span', { class: 'neg', text: t('deadline_passed') }) : m(p.monthlyNeeded)));
    }
    if (g.autoMonthly) meta.push(metaRow(t('auto_monthly'), h('span', null, m(g.autoMonthly), ' ', t('per_month'))));
    return h('article', { class: 'card goal' },
      h('div', { class: 'goal-top' },
        h('div', { class: 'ring', css: { '--p': pct.toFixed(1) }, role: 'img', 'aria-label': t('pct_saved', { p: Math.round(pct) }) }, h('span', { text: Math.round(pct) + '%' })),
        h('div', { class: 'goal-info' },
          h('h3', { class: 'goal-name' }, h('span', { 'aria-hidden': 'true', text: (g.icon || '🎯') + ' ' }), g.name),
          h('p', null, m(p.saved), h('span', { class: 'muted', text: ' ' + t('of') + ' ' }), m(p.target, false, 'muted')),
          status ? h('span', { class: 'badge st-' + status, text: t('status_' + status) }) : null)),
      h('dl', { class: 'goal-meta' }, meta),
      h('div', { class: 'goal-actions' },
        h('button', { type: 'button', class: 'btn primary', text: t('deposit'), onclick: function () { contributeSheet(g, 1); } }),
        h('button', { type: 'button', class: 'btn ghost', text: t('withdraw'), disabled: p.saved <= 0, onclick: function () { contributeSheet(g, -1); } }),
        confirmBtn(t('archive'), 'ghost small-txt', function () {
          act(function () { return Core.updateGoal ? Core.updateGoal(state, g.id, { archived: true }) : (g.archived = true); }, t('goal_archived'));
        })));
  }
  function metaRow(label, valueNode) { return h('div', { class: 'meta-row' }, h('dt', { text: label }), h('dd', null, valueNode)); }

  // ------------------------------------------------------------------ More tab
  function goMore(sub) { view = 'more'; moreSub = sub; render(); window.scrollTo(0, 0); }
  function goPro() { closeSheet(); goMore('pro'); }
  function viewMore() {
    if (!moreSub) {
      var items = [
        ['budgets', '📊', t('budgets'), t('budgets_desc')],
        ['recurring', '🔁', t('recurring'), t('recurring_desc')],
        ['insights', '📈', t('insights'), t('insights_desc')],
        ['household', '👨‍👩‍👧', t('household'), t('household_desc')],
        ['settings', '⚙️', t('settings'), t('settings_desc')],
        ['pro', '⭐', t('pro_title'), isPro() ? t('pro_active') : t('pro_desc')]
      ];
      return [pageHead(t('tab_more'), isPro() ? h('span', { class: 'badge pro', text: 'PRO' }) : null),
        h('div', { class: 'card list' }, items.map(function (it) {
          return h('button', { type: 'button', class: 'tx-row', onclick: function () { goMore(it[0]); } },
            catIcon(it[1]), h('span', { class: 'tx-main' }, h('span', { class: 'tx-title', text: it[2] }), h('span', { class: 'tx-sub', text: it[3] })),
            icon('chevNext', 'flip-rtl chev'));
        })),
        h('p', { class: 'muted small pad center', text: t('privacy_note') })];
    }
    var titles = { budgets: t('budgets'), recurring: t('recurring'), insights: t('insights'), household: t('household'), settings: t('settings'), pro: t('pro_title') };
    var head = h('header', { class: 'page-head' },
      h('button', { type: 'button', class: 'icon-btn', 'aria-label': t('back'), onclick: function () { moreSub = null; render(); } }, icon('back', 'flip-rtl')),
      h('h1', { class: 'page-title', text: titles[moreSub] }));
    var body = { budgets: subBudgets, recurring: subRecurring, insights: subInsights, household: subHousehold, settings: subSettings, pro: subPro }[moreSub]();
    return [head, body];
  }

  function subBudgets() {
    var sum = Core.monthSummary(state, monthStart(today));
    var spent = {};
    (sum.byCategory || []).forEach(function (r) { spent[r.catId] = r.spent; });
    var cats = activeCats('expense');
    var total = cats.reduce(function (a, c) { return a + (c.budget || 0); }, 0);
    var form = h('form', { class: 'card budgets-form', novalidate: true },
      h('p', { class: 'muted small', text: t('budgets_help') }),
      cats.map(function (c) {
        return h('label', { class: 'budget-input-row' }, catIcon(c.icon),
          h('span', { class: 'tx-main' }, h('span', { class: 'tx-title', text: catName(c) }),
            h('span', { class: 'tx-sub' }, c.kind ? t('ckind_' + c.kind) + ' · ' : '', t('spent_x', { x: money(spent[c.id] || 0) }))),
          amountInput('b_' + c.id, c.budget || '', { 'aria-label': t('budget_for', { c: catName(c) }) }));
      }),
      h('p', { class: 'total-line' }, t('total_budget'), ' ', m(Core.round(total, cur()))),
      h('button', { type: 'submit', class: 'btn primary block', text: t('save_budgets') }));
    bindSubmit(form, function (f) {
      // validate everything first, then apply
      var vals = cats.map(function (c) { return { id: c.id, v: readAmount(val(f, 'b_' + c.id) || '0', { allowZero: true }) }; });
      vals.forEach(function (x) { if (Core.setBudget) Core.setBudget(state, x.id, x.v); else cat(x.id).budget = x.v; });
      return { msg: t('budgets_saved') };
    }, false);
    return form;
  }

  function subRecurring() {
    var list = state.recurring.slice().sort(function (a, b) { return (a.nextDate || '') < (b.nextDate || '') ? -1 : 1; });
    var out = [h('div', { class: 'section-head' },
      h('p', { class: 'muted small', text: isPro() ? t('recurring_help') : t('free_recurring_note', { n: list.length, max: Core.limits.freeRecurring }) }),
      h('button', { type: 'button', class: 'btn small primary', onclick: function () { recurringSheet(); } }, '+ ', t('add')))];
    if (!list.length) { out.push(emptyState('🔁', t('no_recurring'), t('add_recurring'), function () { recurringSheet(); })); return out; }
    out.push(h('div', { class: 'card list' }, list.map(function (r) {
      var isGoal = r.kind === 'goal';
      var c = isGoal ? null : cat(r.catId);
      var g = isGoal ? find(state.goals, r.goalId) : null;
      var title = isGoal ? t('goal_saving_x', { g: g ? g.name : t('unknown') }) : (r.note || catName(c));
      var sched = r.freq === 'weekly' ? t('weekly_on', { d: weekdayName(r.day) }) : t('monthly_on', { d: r.day });
      var subs = [sched];
      if (r.active !== false && r.nextDate) subs.push(t('next_on', { d: fmtDate(r.nextDate) }));
      if (r.remainingCount != null) subs.push(t('n_left', { n: r.remainingCount }));
      if (r.walletId && wallets().length > 1) subs.push(walletName(r.walletId));
      var editable = !isGoal && !r.loanId;
      return h('div', { class: 'rec-row' + (r.active === false ? ' inactive' : '') },
        h('button', { type: 'button', class: 'tx-row', disabled: !editable, onclick: editable ? function () { recurringSheet(r); } : null },
          catIcon(isGoal ? (g && g.icon) || '🎯' : r.loanId ? '🏦' : (c && c.icon)),
          h('span', { class: 'tx-main' }, h('span', { class: 'tx-title', text: title }), h('span', { class: 'tx-sub', text: subs.join(' · ') })),
          m(r.type === 'income' ? r.amount : -r.amount, true, 'tx-amt ' + (r.type === 'income' ? 'pos' : 'neg'))),
        h('div', { class: 'row-actions' },
          h('label', { class: 'switch' },
            h('input', { type: 'checkbox', role: 'switch', checked: r.active !== false, onchange: function (e) {
              var on = e.target.checked;
              act(function () { return Core.updateRecurring(state, r.id, { active: on }, today); }, on ? t('recurring_on') : t('recurring_off'));
            } }),
            h('span', { class: 'switch-ui', 'aria-hidden': 'true' }), h('span', { class: 'switch-label', text: t('active') })),
          confirmBtn(t('delete'), 'ghost danger-txt', function () { act(function () { return Core.deleteRecurring(state, r.id); }, t('deleted')); })));
    })));
    return out;
  }

  function subInsights() {
    var prev = Core.addMonths(month, -1);
    var a = Core.monthSummary(state, month), b = Core.monthSummary(state, prev);
    var out = [monthNav(), h('p', { class: 'muted small center', text: t('vs_month', { a: fmtMonth(month), b: fmtMonth(prev) }) })];
    function cmp(label, x, y, goodWhenUp) {
      var diff = x - y, pct = y > 0 ? Math.round(diff / y * 100) : null;
      var good = diff === 0 ? null : (diff > 0) === goodWhenUp;
      return h('div', { class: 'stat' }, h('span', { class: 'stat-label', text: label }), h('span', { class: 'stat-value' }, m(x)),
        h('span', { class: 'delta ' + (good == null ? '' : good ? 'good' : 'bad') },
          diff === 0 ? t('no_change') : (diff > 0 ? '▲ ' : '▼ ') + (pct == null ? t('new_label') : Math.abs(pct) + '%')));
    }
    out.push(h('div', { class: 'stats' }, cmp(t('expenses'), a.expense, b.expense, false), cmp(t('income'), a.income, b.income, true), cmp(t('net'), a.net, b.net, true)));
    if (a.expense !== b.expense && b.expense > 0) {
      out.push(h('p', { class: 'insight-line', text: a.expense < b.expense ? t('insight_less', { x: money(b.expense - a.expense) }) : t('insight_more', { x: money(a.expense - b.expense) }) }));
    }
    var map = {};
    (a.byCategory || []).forEach(function (r) { map[r.catId] = { cur: r.spent, last: 0 }; });
    (b.byCategory || []).forEach(function (r) { (map[r.catId] = map[r.catId] || { cur: 0, last: 0 }).last = r.spent; });
    var rows = Object.keys(map).filter(function (k) { return map[k].cur > 0 || map[k].last > 0; })
      .sort(function (x, y) { return map[y].cur - map[x].cur; });
    var max = rows.reduce(function (mx, k) { return Math.max(mx, map[k].cur, map[k].last); }, 0) || 1;
    if (rows.length && a.expense > 0) {
      var top = cat(rows[0]);
      out.push(h('p', { class: 'insight-line', text: t('insight_top', { c: catName(top), p: Math.round(map[rows[0]].cur / a.expense * 100) }) }));
    }
    out.push(sectionHead(t('by_category')));
    if (!rows.length) { out.push(emptyState('📈', t('no_data_month'))); return out; }
    out.push(h('div', { class: 'card list' }, rows.map(function (k) {
      var c = cat(k), x = map[k], diff = x.cur - x.last;
      return h('div', { class: 'budget-row' },
        h('div', { class: 'budget-top' }, catIcon(c && c.icon), h('span', { class: 'budget-name', text: catName(c) }),
          h('span', { class: 'budget-amt' }, m(x.cur),
            h('span', { class: 'delta ' + (diff > 0 ? 'bad' : diff < 0 ? 'good' : ''), text: ' ' + (x.last > 0 ? (diff === 0 ? '=' : (diff > 0 ? '▲' : '▼') + Math.abs(Math.round(diff / x.last * 100)) + '%') : t('new_label')) }))),
        h('div', { class: 'cmp-bars' }, bar(x.cur / max * 100, 'ok', t('this_month')), bar(x.last / max * 100, 'last', t('last_month'))),
        h('p', { class: 'muted small' }, t('last_month'), ': ', m(x.last)));
    })));
    out.push(h('p', { class: 'legend small' }, h('i', { class: 'dot dot-daily' }), t('this_month'), '  ', h('i', { class: 'dot dot-last' }), t('last_month')));
    return out;
  }

  function subHousehold() {
    var ms = members();
    var cm = currentMemberId();
    var out = [h('p', { class: 'muted small', text: t('household_help') })];
    out.push(sectionHead(t('members')));
    out.push(h('div', { class: 'card list', role: 'radiogroup', 'aria-label': t('current_member') }, ms.map(function (x) {
      return h('label', { class: 'member-row' },
        h('input', { type: 'radio', name: 'cur-member', checked: x.id === cm, onchange: function () {
          act(function () { return Core.setCurrentMember(state, x.id); }, t('member_switched', { n: x.name }));
        } }),
        h('span', { class: 'avatar', 'aria-hidden': 'true', text: (x.name || '?').trim().charAt(0).toUpperCase() }),
        h('span', { class: 'tx-main' }, h('span', { class: 'tx-title', text: x.name }), x.id === cm ? h('span', { class: 'tx-sub', text: t('this_is_me') }) : null));
    })));
    var addForm = h('form', { class: 'inline-form', novalidate: true },
      h('label', { class: 'sr-only', for: 'new-member', text: t('member_name') }),
      textInput('name', '', { id: 'new-member', placeholder: t('member_name'), maxlength: 30 }),
      h('button', { type: 'submit', class: 'btn primary', text: t('add') }));
    bindSubmit(addForm, function (f) {
      var name = val(f, 'name');
      if (!name) throw err('err_name');
      Core.addMember(state, name.slice(0, 30));
      return { msg: t('member_added', { n: name }) };
    }, false);
    out.push(addForm);

    out.push(sectionHead(t('share_partner')));
    out.push(h('div', { class: 'card stack' },
      h('p', { class: 'small', text: t('share_partner_help') }),
      h('button', { type: 'button', class: 'btn primary block', text: t('share_partner_btn'), onclick: shareHousehold }),
      fileButton(t('import_partner_btn'), function (text) {
        var r = onCopy(function (draft) { return Core.mergeHousehold(draft, text); });
        if (r) { render(); toast(t('partner_merged', countParams(r.value))); }
      }),
      h('p', { class: 'muted small', text: t('share_partner_note') })));
    return out;
  }
  function countParams(res) {
    var added = res && typeof res === 'object' ? (res.added || 0) : 0;
    var updated = res && typeof res === 'object' ? (res.updated || 0) : 0;
    return { added: added, updated: updated };
  }
  function shareHousehold() {
    var text;
    try { text = exportText(); } catch (e) { handleErr(e); return; }
    var name = 'wafra-household-' + today + '.json';
    var done = false;
    try {
      if (window.File && navigator.canShare) {
        var file = new File([text], name, { type: 'application/json' });
        if (navigator.canShare({ files: [file] })) {
          done = true;
          navigator.share({ files: [file], title: t('app_name') }).catch(function (e) {
            if (e && e.name !== 'AbortError') download(name, text, 'application/json');
          });
        }
      }
    } catch (e) { done = false; }
    if (!done) { download(name, text, 'application/json'); toast(t('file_saved_send')); }
  }
  function exportText() {
    var out = Core.exportJSON(state);
    return typeof out === 'string' ? out : JSON.stringify(out, null, 2);
  }
  function download(name, text, mime) {
    var blob = new Blob([text], { type: mime + ';charset=utf-8' });
    var url = URL.createObjectURL(blob);
    var a = h('a', { href: url, download: name, class: 'sr-only' });
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    setTimeout(function () { URL.revokeObjectURL(url); }, 2000);
  }
  function fileButton(label, onText) {
    var input = h('input', { type: 'file', accept: '.json,application/json', class: 'sr-only' });
    input.addEventListener('change', function () {
      var f = input.files && input.files[0];
      input.value = '';
      if (!f) return;
      if (f.size > 20 * 1024 * 1024) { handleErr(err('err_backup')); return; }
      var reader = new FileReader();
      reader.onload = function () {
        try { onText(String(reader.result || '')); } catch (e) { handleErr(e && e.code ? e : err('err_backup')); }
      };
      reader.onerror = function () { handleErr(err('err_backup')); };
      reader.readAsText(f);
    });
    return h('label', { class: 'btn ghost block file-btn' }, input, label);
  }

  function subSettings() {
    var out = [];
    // Language
    out.push(sectionHead(t('language')));
    out.push(h('div', { class: 'card' }, h('div', { class: 'seg', role: 'group', 'aria-label': t('language') },
      [['ar', 'العربية'], ['en', 'English']].map(function (o) {
        return h('button', { type: 'button', class: 'seg-btn', 'aria-pressed': String(lang() === o[0]), lang: o[0], text: o[1], onclick: function () { setLang(o[0]); } });
      }))));
    // Currency
    out.push(sectionHead(t('currency')));
    out.push(h('div', { class: 'card stack' },
      select('currency', CURRENCIES.map(function (c) { return { value: c, label: c + ' · ' + t('cur_' + c) }; }), cur(), {
        'aria-label': t('currency'),
        onchange: function (e) { var c = e.target.value; act(function () { state.settings.currency = c; nfCache = {}; }, t('currency_changed', { c: c })); }
      }),
      h('p', { class: 'muted small', text: t('currency_note') })));
    // Keypad on launch
    out.push(sectionHead(t('behaviour')));
    out.push(h('div', { class: 'card' }, h('label', { class: 'switch row-switch' },
      h('span', { class: 'tx-main' }, h('span', { class: 'tx-title', text: t('open_on_keypad') }), h('span', { class: 'tx-sub', text: t('open_on_keypad_desc') })),
      h('input', { type: 'checkbox', role: 'switch', checked: state.settings.openOnKeypad !== false, onchange: function (e) {
        var on = e.target.checked; act(function () { state.settings.openOnKeypad = on; }, t('saved'));
      } }),
      h('span', { class: 'switch-ui', 'aria-hidden': 'true' }))));
    // Backup
    out.push(sectionHead(t('backup')));
    out.push(h('div', { class: 'card stack' },
      h('p', { class: 'muted small', text: t('backup_help') }),
      h('button', { type: 'button', class: 'btn primary block', text: t('export_json'), onclick: function () {
        try { download('wafra-backup-' + today + '.json', exportText(), 'application/json'); toast(t('backup_saved')); } catch (e) { handleErr(e); }
      } }),
      fileButton(t('import_json'), function (text) {
        var r = onCopy(function (draft) { return Core.importJSON(draft, text); });
        if (r) { nfCache = {}; applyLang(); render(); toast(t('backup_restored', countParams(r.value))); }
      }),
      h('div', { class: 'btn-row' },
        h('button', { type: 'button', class: 'btn ghost', onclick: function () { exportCSV(true); } }, t('csv_month'), isPro() ? null : h('span', { class: 'badge pro', text: 'PRO' })),
        h('button', { type: 'button', class: 'btn ghost', onclick: function () { exportCSV(false); } }, t('csv_all'), isPro() ? null : h('span', { class: 'badge pro', text: 'PRO' })))));
    out.push(h('button', { type: 'button', class: 'btn ghost block', onclick: function () { goMore('pro'); } }, '⭐ ', t('pro_title'), isPro() ? h('span', { class: 'badge pro', text: 'PRO' }) : null));
    // Demo + reset
    out.push(sectionHead(t('data')));
    var resetInput = textInput('confirm', '', { placeholder: t('reset_word'), 'aria-label': t('reset_type_label', { w: t('reset_word') }) });
    var resetBtn = h('button', { type: 'submit', class: 'btn danger block', text: t('reset_all'), disabled: true });
    resetInput.addEventListener('input', function () { resetBtn.disabled = resetInput.value.trim().toLowerCase() !== String(t('reset_word')).toLowerCase(); });
    var resetForm = h('form', { class: 'stack', novalidate: true },
      h('p', { class: 'small', text: t('reset_desc', { w: t('reset_word') }) }), resetInput, resetBtn);
    resetForm.addEventListener('submit', function (e) {
      e.preventDefault();
      if (resetInput.value.trim().toLowerCase() !== String(t('reset_word')).toLowerCase()) return;
      var l = lang(), before = state;
      state = freshState();
      state.settings.lang = l;
      var st = persist();
      if (st !== 'ok') { if (st === 'fail') state = before; render(); return; }
      view = 'home'; moreSub = null; ob = { step: 0, currency: 'JOD', salary: '', payday: 1, received: true };
      render();
      toast(t('reset_done'));
    });
    out.push(h('div', { class: 'card stack' },
      h('p', { class: 'small', text: t('demo_desc') }),
      confirmBtn(t('load_demo'), 'ghost block', loadDemo),
      h('hr'),
      resetForm));
    out.push(h('p', { class: 'muted small center pad', text: t('version_x', { v: '2.0' }) }));
    return out;
  }
  function subPro() {
    var out = [];
    if (isPro()) {
      out.push(h('div', { class: 'card stack pro-card' },
        h('p', { class: 'pro-ok', text: '✅ ' + t('pro_active') }),
        h('p', { class: 'small', text: t('pro_your_code') }),
        h('p', { class: 'code', dir: 'ltr', text: state.settings.proCode }),
        h('p', { class: 'muted small', text: t('pro_keep_code') })));
    } else {
      var proForm = h('form', { class: 'card stack pro-card', novalidate: true },
        h('p', { class: 'small', text: t('pro_pitch') }),
        h('ul', { class: 'pro-list' }, ['pro_f1', 'pro_f2', 'pro_f3', 'pro_f4'].map(function (k) { return h('li', { text: t(k) }); })),
        h('p', { class: 'small', text: t('pro_how') }),
        field(t('pro_code'), textInput('code', '', { dir: 'ltr', placeholder: 'WAFRA-XXXX-YYYY', autocapitalize: 'characters', spellcheck: 'false', maxlength: 20 })),
        h('p', { class: 'muted small', text: t('pro_device_note') }),
        h('button', { type: 'submit', class: 'btn primary block', text: t('unlock') }));
      bindSubmit(proForm, function (f) {
        var code = val(f, 'code').toUpperCase();
        if (Core.activatePro) Core.activatePro(state, code);
        else { if (!Core.validateProCode(code)) throw err('err_pro_code'); state.settings.proCode = code; }
        return { msg: t('pro_unlocked') };
      }, false);
      out.push(proForm);
    }
    return out;
  }
  function exportCSV(thisMonth) {
    if (!isPro()) { handleErr(err('err_pro_required')); return; }
    try {
      var r = Core.monthRange(month);
      var csv = thisMonth ? Core.toCSV(state, r.from, r.to) : Core.toCSV(state);
      if (csv.charAt(0) !== '﻿') csv = '﻿' + csv; // Excel needs the BOM for Arabic
      download('wafra-' + (thisMonth ? month.slice(0, 7) : 'all') + '.csv', csv, 'text/csv');
      toast(t('csv_saved'));
    } catch (e) { handleErr(e); }
  }
  function loadDemo() {
    var l = lang(), c = cur();
    var r = onCopy(function (draft) {
      var res = Core.loadDemo(draft, today);
      draft.settings.lang = l;
      draft.settings.currency = draft.settings.currency || c;
      draft.settings.onboarded = true;
      return res;
    });
    if (r) { month = monthStart(today); view = 'home'; moreSub = null; render(); toast(t('demo_loaded')); }
  }
  function setLang(l) {
    if (l === lang()) return;
    state.settings.lang = l;
    nfCache = {};
    applyLang();
    persist(); // failure is reported by persist; the UI still switches for this session
    render();
    if (kp.open) renderKeypad(); // keeps amount, note, date (they live in kp, not the DOM)
  }
  function toggleLang() { setLang(lang() === 'ar' ? 'en' : 'ar'); }

  // ------------------------------------------------------------------ sheets: wallets / transfers / debts / loans / assets / gold
  function walletSheet(w) {
    var kinds = ['cash', 'bank', 'ewallet', 'card'];
    var body = [
      field(t('wallet_name'), textInput('name', w ? w.name : '', { maxlength: 30, required: true })),
      field(t('wallet_kind'), select('kind', kinds.map(function (k) { return { value: k, label: WALLET_ICONS[k] + ' ' + t('wkind_' + k) }; }), w ? w.kind : 'cash')),
      field(t('opening_balance'), amountInput('opening', w ? w.openingBalance : ''), t('opening_balance_hint'))
    ];
    var extra = w ? confirmBtn(t('archive'), 'ghost danger-txt', function () {
      if (act(function () { return Core.archiveWallet(state, w.id); }, t('wallet_archived'))) closeSheet();
    }) : null;
    formSheet(w ? t('edit_wallet') : t('add_wallet'), body, function (f) {
      var name = val(f, 'name');
      if (!name) throw err('err_name');
      var kind = val(f, 'kind');
      var data = { name: name, kind: kind, icon: WALLET_ICONS[kind], openingBalance: readAmount(val(f, 'opening') || '0', { allowZero: true }) };
      if (w) Core.updateWallet(state, w.id, data); else Core.addWallet(state, data);
      return { msg: t('saved') };
    }, { extra: extra });
  }
  function debtSheet() {
    var ws = walletOptions(true);
    var body = [
      seg('direction', [{ value: 'lent', label: t('dir_lent') }, { value: 'borrowed', label: t('dir_borrowed') }], 'lent'),
      field(t('person'), textInput('person', '', { maxlength: 40, autocomplete: 'name' })),
      field(t('phone_optional'), h('input', { type: 'tel', name: 'phone', dir: 'ltr', inputmode: 'tel', autocomplete: 'tel', placeholder: '07XXXXXXXX', maxlength: 20 }), t('phone_hint')),
      field(t('amount'), amountInput('amount', '')),
      h('div', { class: 'row2' }, field(t('date'), dateInput('date', today)), field(t('due_date_optional'), dateInput('due', ''))),
      field(t('wallet'), select('wallet', ws, ''), t('debt_wallet_hint')),
      field(t('note_optional'), textInput('note', '', { maxlength: 80 }))
    ];
    formSheet(t('add_debt'), body, function (f) {
      var person = val(f, 'person');
      if (!person) throw err('err_name');
      Core.addDebt(state, { person: person, phone: val(f, 'phone'), direction: radioVal(f, 'direction') || 'lent', amount: readAmount(val(f, 'amount')),
        date: val(f, 'date') || today, dueDate: val(f, 'due') || undefined, walletId: val(f, 'wallet') || undefined, note: val(f, 'note') });
      return { msg: t('debt_added') };
    });
  }
  function payDebtSheet(d, outstanding) {
    var body = [
      h('p', { class: 'sheet-lead' }, d.person, ' · ', t('outstanding'), ' ', m(outstanding)),
      field(t('amount'), amountInput('amount', outstanding)),
      field(t('wallet'), select('wallet', walletOptions(true), defaultWalletId() || '')),
      field(t('date'), dateInput('date', today))
    ];
    formSheet(d.direction === 'lent' ? t('record_payment_in') : t('pay'), body, function (f) {
      Core.payDebt(state, d.id, readAmount(val(f, 'amount')), val(f, 'date') || today, val(f, 'wallet') || undefined);
      var closed = find(state.debts, d.id);
      return { msg: closed && closed.closed ? t('debt_closed') : t('payment_saved') };
    });
  }
  function loanSheet() {
    var body = [
      field(t('loan_name'), textInput('name', '', { placeholder: t('loan_name_ph'), maxlength: 40 })),
      field(t('lender'), textInput('lender', '', { maxlength: 40 })),
      h('div', { class: 'row2' }, field(t('monthly_payment'), amountInput('monthly', '')),
        field(t('total_months'), h('input', { type: 'text', name: 'months', inputmode: 'numeric', dir: 'ltr', autocomplete: 'off', placeholder: '48', maxlength: 3 }))),
      h('div', { class: 'row2' }, field(t('start_date'), dateInput('start', today)), field(t('wallet'), select('wallet', walletOptions(false), defaultWalletId() || '')))
    ];
    formSheet(t('add_loan'), body, function (f) {
      var name = val(f, 'name');
      if (!name) throw err('err_name');
      var months = Number(String(val(f, 'months')).replace(/[٠-٩]/g, function (c) { return String(c.charCodeAt(0) - 0x0660); }));
      if (!(months >= 1 && months <= 600 && months % 1 === 0)) throw err('err_loan');
      Core.addInstallmentLoan(state, { name: name, lender: val(f, 'lender'), monthlyPayment: readAmount(val(f, 'monthly')), totalMonths: months,
        startDate: val(f, 'start') || today, walletId: val(f, 'wallet') || undefined }, today);
      var posted = safe(function () { return Core.postDueRecurring(state, today); }, []);
      return { msg: posted.length ? t('loan_added_posted', { n: posted.length }) : t('loan_added') };
    });
  }
  function assetSheet(a) {
    var kind = a ? a.kind : 'gold';
    var goldBox, valueBox;
    function sync(k) { goldBox.hidden = k !== 'gold'; valueBox.hidden = k === 'gold'; }
    goldBox = h('div', { class: 'row2' },
      field(t('grams'), amountInput('grams', a && a.grams, { placeholder: '0' })),
      field(t('karat'), select('karat', KARATS.map(function (k) { return { value: k, label: t('karat_x', { k: k }) }; }), a && a.karat ? a.karat : 21)));
    valueBox = field(t('current_value'), amountInput('value', a && a.value), t('current_value_hint'));
    var body = [
      seg('kind', ['gold', 'property', 'vehicle', 'other'].map(function (k) { return { value: k, label: ASSET_ICONS[k] + ' ' + t('akind_' + k) }; }), kind,
        function (e) { sync(e.target.value); }),
      field(t('asset_name'), textInput('name', a ? a.name : '', { placeholder: t('asset_name_ph'), maxlength: 40 })),
      goldBox, valueBox,
      field(t('note_optional'), textInput('note', a ? a.note : '', { maxlength: 80 }))
    ];
    sync(kind);
    var extra = a ? confirmBtn(t('delete'), 'ghost danger-txt', function () {
      if (act(function () { return Core.deleteAsset(state, a.id); }, t('deleted'))) closeSheet();
    }) : null;
    formSheet(a ? t('edit_asset') : t('add_asset'), body, function (f) {
      var k = radioVal(f, 'kind') || 'gold';
      var name = val(f, 'name') || t('akind_' + k);
      var data = { kind: k, name: name, note: val(f, 'note'), date: a ? a.date : today };
      if (k === 'gold') { data.grams = readAmount(val(f, 'grams')); data.karat = Number(val(f, 'karat')); }
      else data.value = readAmount(val(f, 'value'));
      if (a) Core.updateAsset(state, a.id, data); else Core.addAsset(state, data);
      return { msg: t('saved') };
    }, { extra: extra });
  }
  function goldSheet() {
    var gp = state.settings.goldPrices || {};
    var body = [h('p', { class: 'muted small', text: t('gold_help') })].concat(KARATS.map(function (k) {
      return field(t('price_per_gram', { k: k }), amountInput('k' + k, gp[k]));
    }));
    formSheet(t('gold_prices'), body, function (f) {
      var p = {};
      KARATS.forEach(function (k) { var v = readAmount(val(f, 'k' + k), { optional: true }); if (v != null) p[k] = v; });
      if (!Object.keys(p).length) throw err('err_amount');
      Core.setGoldPrices(state, p, today);
      return { msg: t('gold_saved') };
    });
  }

  // ------------------------------------------------------------------ sheets: goals / recurring
  function goalSheet() {
    var body = [
      field(t('goal_name'), textInput('name', '', { placeholder: t('goal_name_ph'), maxlength: 40 })),
      h('fieldset', { class: 'icon-pick' }, h('legend', { class: 'field-label', text: t('icon') }),
        GOAL_ICONS.map(function (ic, i) {
          return h('label', { class: 'icon-opt' }, h('input', { type: 'radio', name: 'icon', value: ic, checked: i === 0 }), h('span', { text: ic }));
        })),
      field(t('target_amount'), amountInput('target', '')),
      field(t('deadline_optional'), dateInput('deadline', '', { min: today })),
      field(t('auto_monthly_optional'), amountInput('auto', ''), t('auto_monthly_hint')),
      field(t('from_wallet'), select('wallet', walletOptions(true), defaultWalletId() || ''))
    ];
    formSheet(t('new_goal'), body, function (f) {
      var name = val(f, 'name');
      if (!name) throw err('err_name');
      if (!val(f, 'target')) throw err('err_target');
      var target = readAmount(val(f, 'target'));
      var deadline = val(f, 'deadline');
      if (deadline && deadline < today) throw err('err_date');
      var auto = readAmount(val(f, 'auto'), { optional: true });
      var data = { name: name, icon: radioVal(f, 'icon') || '🎯', target: target, walletId: val(f, 'wallet') || undefined };
      if (deadline) data.deadline = deadline;
      if (auto) data.autoMonthly = auto;
      Core.addGoal(state, data);
      return { msg: t('goal_created') };
    });
  }
  function contributeSheet(g, dir) {
    var p = Core.goalProgress(state, g.id, today);
    var body = [
      h('p', { class: 'sheet-lead' }, (g.icon || '🎯') + ' ', g.name, ' · ', t('saved_x_label'), ' ', m(p.saved)),
      field(t('amount'), amountInput('amount', '')),
      field(dir > 0 ? t('from_wallet') : t('to_wallet'), select('wallet', walletOptions(true), defaultWalletId() || '')),
      field(t('date'), dateInput('date', today))
    ];
    formSheet(dir > 0 ? t('deposit_to', { g: g.name }) : t('withdraw_from', { g: g.name }), body, function (f) {
      var amt = readAmount(val(f, 'amount'));
      if (dir < 0 && amt > p.saved) throw err('err_withdraw_exceeds');
      var before = p.milestone || 0;
      Core.contribute(state, g.id, dir * amt, val(f, 'date') || today, val(f, 'wallet') || undefined, '');
      var after = safe(function () { return Core.goalProgress(state, g.id, today).milestone; }, 0) || 0;
      if (dir > 0 && after > before) {
        return { msg: after >= 100 ? t('milestone_done', { g: g.name }) : t('milestone_x', { p: after, g: g.name }), kind: 'celebrate', after: function () { vibrate([15, 60, 15]); } };
      }
      return { msg: dir > 0 ? t('deposit_saved') : t('withdraw_saved') };
    });
  }
  function dayOptions(freq) {
    if (freq === 'weekly') return [0, 1, 2, 3, 4, 5, 6].map(function (i) { return { value: i, label: weekdayName(i) }; });
    var o = [];
    for (var i = 1; i <= 31; i++) o.push({ value: i, label: String(i) });
    return o;
  }
  function recurringSheet(r) {
    var type = r ? r.type : 'expense';
    var freq = r ? r.freq : 'monthly';
    var day = r ? r.day : Number(today.slice(8, 10));
    var catSel = select('catId', [], '');
    var daySel = select('day', [], '');
    function fillCats(tp, selected) {
      clear(catSel);
      activeCats(tp).forEach(function (c) { catSel.appendChild(h('option', { value: c.id, selected: c.id === selected, text: (c.icon || '') + ' ' + catName(c) })); });
    }
    function fillDays(fq, selected) {
      clear(daySel);
      dayOptions(fq).forEach(function (o) { daySel.appendChild(h('option', { value: o.value, selected: String(o.value) === String(selected), text: o.label })); });
    }
    fillCats(type, r && r.catId);
    fillDays(freq, freq === 'weekly' && !r ? Core.dayOfWeek(today) : day);
    var body = [
      seg('type', [{ value: 'expense', label: t('expense') }, { value: 'income', label: t('income') }], type, function (e) { fillCats(e.target.value); }),
      field(t('amount'), amountInput('amount', r ? r.amount : '')),
      field(t('category'), catSel),
      h('div', { class: 'row2' },
        field(t('frequency'), select('freq', [{ value: 'monthly', label: t('monthly') }, { value: 'weekly', label: t('weekly') }], freq,
          { onchange: function (e) { fillDays(e.target.value, e.target.value === 'weekly' ? Core.dayOfWeek(today) : day); } })),
        field(t('day'), daySel)),
      wallets().length ? field(t('wallet'), select('wallet', walletOptions(false), r && r.walletId ? r.walletId : defaultWalletId())) : null,
      field(t('note_optional'), textInput('note', r ? r.note : '', { placeholder: t('recurring_note_ph') }))
    ];
    formSheet(r ? t('edit_recurring') : t('add_recurring'), body, function (f) {
      var data = { type: radioVal(f, 'type') || 'expense', amount: readAmount(val(f, 'amount')), catId: val(f, 'catId'),
        freq: val(f, 'freq'), day: Number(val(f, 'day')), note: val(f, 'note') };
      if (f.elements.wallet) data.walletId = val(f, 'wallet') || undefined;
      if (r) Core.updateRecurring(state, r.id, data, today); else Core.addRecurring(state, data, today);
      var posted = Core.postDueRecurring(state, today) || [];
      return { msg: posted.length ? t('recurring_saved_posted', { n: posted.length }) : t('recurring_saved') };
    });
  }

  // ------------------------------------------------------------------ Quick Add: calculator keypad
  function newKeypadState() {
    return { open: false, id: null, editId: null, type: 'expense', expr: '', justEvaluated: false, catId: null,
      walletId: null, toWalletId: null, memberId: null, note: '', date: null, panel: 'cats', busy: false };
  }
  function openKeypad(tx, type) {
    if (recovery || !state.settings.onboarded) return;
    kp = newKeypadState();
    kp.open = true;
    kp.date = today;
    kp.walletId = defaultWalletId();
    kp.memberId = currentMemberId();
    if (tx) {
      kp.editId = tx.id; kp.id = tx.id; kp.type = tx.type; kp.expr = plainNum(tx.amount); kp.catId = tx.catId || null;
      kp.walletId = tx.walletId || kp.walletId; kp.toWalletId = tx.toWalletId || null; kp.memberId = tx.memberId || kp.memberId;
      kp.note = tx.note || ''; kp.date = tx.date;
    } else {
      kp.id = Core.uid(); // one id per open sheet: a double tap can never post twice
      kp.type = type || 'expense';
      if (kp.type === 'transfer') kp.toWalletId = otherWallet(kp.walletId);
    }
    renderKeypad();
    openSheet($('sheet-add'));
    var focusEl = $('sheet-add').querySelector('.kp-display');
    if (focusEl) { try { focusEl.focus({ preventScroll: true }); } catch (e) { /* ignore */ } }
  }
  function otherWallet(id) { var o = wallets().filter(function (w) { return w.id !== id; }); return o.length ? o[0].id : null; }
  function sym(expr) { return expr.replace(/\*/g, '×').replace(/\//g, '÷').replace(/-/g, '−').replace(/([+×÷−])/g, ' $1 '); }
  function hasOp(expr) { return /[+\-*/]/.test(expr); }
  /** Live value of the expression (trailing operator ignored). NaN when invalid/empty. */
  function kpValue() {
    var e = kp.expr.replace(/[+\-*/.]+$/, '');
    if (!e) return NaN;
    try {
      var v = Core.evalExpr ? Core.evalExpr(sym(e).replace(/\s/g, '')) : Core.parseAmount(e);
      return isFinite(v) ? Core.round(v, cur()) : NaN;
    } catch (x) { return NaN; }
  }
  function kpPress(k) {
    vibrate(10);
    var e = kp.expr;
    var seg2 = e.split(/[+\-*/]/).pop();
    if (/^[0-9]$/.test(k)) {
      if (kp.justEvaluated) { e = ''; seg2 = ''; }
      if (seg2.indexOf('.') >= 0 && seg2.split('.')[1].length >= decimals()) return blink(); // excess precision
      if (seg2 === '0') e = e.slice(0, -1);
      if (e.length >= MAX_EXPR) return blink();
      e += k;
    } else if (k === '.') {
      if (kp.justEvaluated) { e = ''; seg2 = ''; }
      if (seg2.indexOf('.') >= 0) return blink();
      e += seg2 === '' ? '0.' : '.';
    } else if (/^[+\-*/]$/.test(k)) {
      if (!e) return blink();
      if (/[+\-*/]$/.test(e)) e = e.slice(0, -1);
      else if (/\.$/.test(e)) e = e.slice(0, -1);
      e += k;
    } else if (k === 'back') {
      e = kp.justEvaluated ? '' : e.slice(0, -1);
    } else if (k === 'clear') {
      e = '';
    } else if (k === '=') {
      var v = kpValue();
      if (!isFinite(v)) { if (hasOp(e)) handleErr(err('err_expr')); return; }
      e = plainNum(v);
      kp.expr = e; kp.justEvaluated = true;
      updateKpDisplay();
      return;
    }
    kp.justEvaluated = false;
    kp.expr = e;
    updateKpDisplay();
  }
  function blink() {
    var d = $('sheet-add').querySelector('.kp-display');
    if (d) { d.classList.remove('shake'); void d.offsetWidth; d.classList.add('shake'); }
  }
  function updateKpDisplay() {
    var root = $('sheet-add');
    var exprEl = root.querySelector('.kp-expr'), resEl = root.querySelector('.kp-result'), picks = root.querySelector('.kp-picks');
    if (!exprEl) return;
    exprEl.textContent = kp.expr ? sym(kp.expr) : (0).toFixed(decimals());
    exprEl.classList.toggle('placeholder', !kp.expr);
    var v = kpValue();
    // calculator-style LTR result: digits then ISO code (no RTL currency marks inside the LTR display)
    var plain = function (n) { return new Intl.NumberFormat('en-US', { minimumFractionDigits: decimals(), maximumFractionDigits: decimals() }).format(n) + ' ' + cur(); };
    resEl.textContent = hasOp(kp.expr) ? (isFinite(v) ? '= ' + plain(v) : '…') : (kp.expr && isFinite(v) ? plain(v) : '');
    if (picks) picks.hidden = !!kp.expr || !!kp.editId || kp.type === 'transfer';
    root.querySelector('.kp-display').setAttribute('aria-label', t('amount') + ': ' + (isFinite(v) ? money(v) : '0'));
  }
  function orderedCats(type) {
    var cats = activeCats(type), seen = {}, out = [];
    var recent = state.tx.filter(function (x) { return x.type === type && !x.recurringId; })
      .sort(function (a, b) { return (b.created || b.date) < (a.created || a.date) ? -1 : 1; });
    for (var i = 0; i < recent.length && out.length < cats.length; i++) {
      var c = recent[i].catId;
      if (!seen[c] && cats.some(function (x) { return x.id === c; })) { seen[c] = 1; out.push(cat(c)); }
    }
    cats.forEach(function (c) { if (!seen[c.id]) out.push(c); });
    return out;
  }
  function chip(label, selected, onclick, extraCls) {
    return h('button', { type: 'button', class: 'chip' + (selected ? ' selected' : '') + (extraCls ? ' ' + extraCls : ''), 'aria-pressed': String(!!selected), onclick: onclick }, label);
  }
  function renderKeypad() {
    var root = clear($('sheet-add'));
    var editing = !!kp.editId;
    // header: close · type toggle · language · delete
    var typeSeg = h('div', { class: 'seg kp-type', role: 'radiogroup', 'aria-label': t('type') }, [['expense', t('expense')], ['income', t('income')], ['transfer', t('transfer')]]
      .filter(function (o) { return o[0] !== 'transfer' || wallets().length > 1 || kp.type === 'transfer'; })
      .map(function (o) {
        return h('button', { type: 'button', role: 'radio', class: 'seg-btn', 'aria-checked': String(kp.type === o[0]), text: o[1],
          disabled: editing && (o[0] === 'transfer') !== (kp.type === 'transfer'),
          onclick: function () {
            if (kp.type === o[0]) return;
            kp.type = o[0]; kp.catId = null; kp.panel = 'cats';
            if (kp.type === 'transfer' && (!kp.toWalletId || kp.toWalletId === kp.walletId)) kp.toWalletId = otherWallet(kp.walletId);
            vibrate(10); renderKeypad();
          } });
      }));
    root.appendChild(h('div', { class: 'kp-head' },
      h('button', { type: 'button', class: 'icon-btn', 'aria-label': t('close'), onclick: closeSheet }, icon('close')),
      h('h2', { id: 'add-title', class: 'sr-only', text: editing ? t('edit_transaction') : t('add_transaction') }),
      typeSeg,
      h('button', { type: 'button', class: 'icon-btn lang-mini', 'aria-label': t('switch_language'), onclick: toggleLang, text: lang() === 'ar' ? 'EN' : 'ع' }),
      editing ? h('button', { type: 'button', class: 'icon-btn danger-txt', 'aria-label': t('delete'), onclick: kpDelete }, icon('trash')) : null));

    // quick picks (one tap = saved, with Undo)
    if (!editing && kp.type !== 'transfer') {
      var picks = safe(function () { return Core.quickPicks(state, 6, today); }, []).filter(function (p) { return cat(p.catId); });
      if (picks.length) {
        root.appendChild(h('div', { class: 'kp-picks chips-row', role: 'group', 'aria-label': t('quick_picks'), hidden: !!kp.expr },
          picks.map(function (p) {
            var c = cat(p.catId);
            return h('button', { type: 'button', class: 'chip pick ' + (p.type === 'income' ? 'pos' : ''), 'aria-label': t('quick_add_x', { c: catName(c), a: money(p.amount) }),
              onclick: function () { quickPick(p); } }, (c.icon || '') + ' ', h('bdi', { text: money(p.amount) }));
          })));
      }
    }
    // display (always LTR, like a calculator)
    root.appendChild(h('div', { class: 'kp-display', dir: 'ltr', tabindex: '-1', role: 'status', 'aria-live': 'polite' },
      h('div', { class: 'kp-expr' }), h('div', { class: 'kp-result' })));

    // panel: categories / wallets / members / note+date
    root.appendChild(kpPanel());
    // meta chips: wallet · member · note · date
    var meta = h('div', { class: 'kp-meta chips-row' });
    var ws = wallets();
    if (ws.length) {
      var w = wallet(kp.walletId);
      meta.appendChild(chip((kp.type === 'transfer' ? t('from') + ': ' : '') + (w ? (w.icon || WALLET_ICONS[w.kind] || '') + ' ' + w.name : t('wallet')), kp.panel === 'wallet',
        function () { kp.panel = kp.panel === 'wallet' ? 'cats' : 'wallet'; renderKeypad(); }, 'meta'));
    }
    if (members().length > 1) {
      meta.appendChild(chip('👤 ' + (memberName(kp.memberId) || t('member')), kp.panel === 'member', function () { kp.panel = kp.panel === 'member' ? 'cats' : 'member'; renderKeypad(); }, 'meta'));
    }
    meta.appendChild(chip('📝 ' + (kp.note ? kp.note : t('note')), kp.panel === 'more', function () { kp.panel = kp.panel === 'more' ? 'cats' : 'more'; renderKeypad(); }, 'meta note-chip'));
    meta.appendChild(chip('📅 ' + (kp.date === today ? t('today') : fmtDate(kp.date)), kp.panel === 'more', function () { kp.panel = kp.panel === 'more' ? 'cats' : 'more'; renderKeypad(); }, 'meta'));
    root.appendChild(meta);

    // keypad grid 4x5 (LTR layout like the OS calculator)
    var keys = [
      ['7', '7'], ['8', '8'], ['9', '9'], ['/', '÷', 'op'],
      ['4', '4'], ['5', '5'], ['6', '6'], ['*', '×', 'op'],
      ['1', '1'], ['2', '2'], ['3', '3'], ['-', '−', 'op'],
      ['.', '.'], ['0', '0'], ['back', '⌫', 'fn'], ['+', '+', 'op'],
      ['clear', 'C', 'fn'], ['=', '=', 'op']
    ];
    var labels = { back: t('key_back'), clear: t('key_clear'), '/': t('key_div'), '*': t('key_mul'), '-': t('key_minus'), '+': t('key_plus'), '=': t('key_equals'), '.': t('key_dot') };
    var grid = h('div', { class: 'keypad', dir: 'ltr', role: 'group', 'aria-label': t('keypad') }, keys.map(function (k) {
      return h('button', { type: 'button', class: 'key' + (k[2] ? ' key-' + k[2] : ''), 'aria-label': labels[k[0]] || null, text: k[1],
        onclick: function () { kpPress(k[0]); } });
    }));
    grid.appendChild(h('button', { type: 'button', id: 'kp-save', class: 'key key-save', text: editing ? t('update') : t('save'), onclick: kpSave }));
    root.appendChild(grid);
    updateKpDisplay();
  }
  function kpPanel() {
    var p = h('div', { class: 'kp-panel' });
    if (kp.panel === 'wallet') {
      p.appendChild(h('div', { class: 'chips-row', role: 'group', 'aria-label': t('wallet') }, wallets().map(function (w) {
        return chip((w.icon || WALLET_ICONS[w.kind] || '') + ' ' + w.name, kp.walletId === w.id, function () {
          kp.walletId = w.id;
          if (kp.type === 'transfer' && kp.toWalletId === w.id) kp.toWalletId = otherWallet(w.id);
          kp.panel = 'cats'; vibrate(10); renderKeypad();
        });
      })));
    } else if (kp.panel === 'member') {
      p.appendChild(h('div', { class: 'chips-row', role: 'group', 'aria-label': t('member') }, members().map(function (x) {
        return chip('👤 ' + x.name, kp.memberId === x.id, function () { kp.memberId = x.id; kp.panel = 'cats'; vibrate(10); renderKeypad(); });
      })));
    } else if (kp.panel === 'more') {
      p.appendChild(h('div', { class: 'kp-more' },
        h('label', { class: 'field grow' }, h('span', { class: 'sr-only', text: t('note') }),
          h('input', { type: 'text', value: kp.note, maxlength: 80, placeholder: t('note_optional'), autocomplete: 'off', enterkeyhint: 'done',
            oninput: function (e) { kp.note = e.target.value; }, onkeydown: function (e) { if (e.key === 'Enter') { e.preventDefault(); kp.panel = 'cats'; renderKeypad(); } } })),
        h('label', { class: 'field' }, h('span', { class: 'sr-only', text: t('date') }),
          h('input', { type: 'date', value: kp.date, onchange: function (e) { if (e.target.value) kp.date = e.target.value; } })),
        h('button', { type: 'button', class: 'btn small primary', text: t('done'), onclick: function () { kp.panel = 'cats'; renderKeypad(); } })));
    } else if (kp.type === 'transfer') {
      p.appendChild(h('div', { class: 'chips-row', role: 'radiogroup', 'aria-label': t('to_wallet') },
        h('span', { class: 'chips-label', text: t('to') + ':' }),
        wallets().filter(function (w) { return w.id !== kp.walletId; }).map(function (w) {
          return chip((w.icon || WALLET_ICONS[w.kind] || '') + ' ' + w.name, kp.toWalletId === w.id, function () { kp.toWalletId = w.id; vibrate(10); renderKeypad(); });
        })));
    } else {
      p.appendChild(h('div', { class: 'chips-row cats-row', role: 'radiogroup', 'aria-label': t('category') }, orderedCats(kp.type).map(function (c) {
        var b = chip((c.icon || '') + ' ' + catName(c), kp.catId === c.id, function () {
          kp.catId = c.id; vibrate(10);
          Array.prototype.forEach.call(p.querySelectorAll('.chip'), function (x) { x.classList.remove('selected'); x.setAttribute('aria-pressed', 'false'); });
          b.classList.add('selected'); b.setAttribute('aria-pressed', 'true');
        });
        b.setAttribute('role', 'radio');
        b.setAttribute('aria-checked', String(kp.catId === c.id));
        return b;
      })));
    }
    return p;
  }
  function kpSave() {
    if (kp.busy) return;
    var btn = $('kp-save');
    kp.busy = true;
    if (btn) btn.disabled = true;
    var ok = false;
    try {
      var amount = kpValue();
      if (!isFinite(amount)) throw err(hasOp(kp.expr) ? 'err_expr' : 'err_amount');
      if (!(amount > 0)) throw err('err_amount');
      var isNew = !kp.editId;
      if (kp.type === 'transfer') {
        if (!kp.toWalletId || kp.toWalletId === kp.walletId) throw err('err_wallet');
        var tdata = { fromWalletId: kp.walletId, toWalletId: kp.toWalletId, amount: amount, date: kp.date, note: kp.note, memberId: kp.memberId };
        if (isNew && !find(state.tx, kp.id)) Core.addTransfer(state, Object.assign({ id: kp.id }, tdata));
        else Core.updateTx(state, kp.id, { amount: amount, date: kp.date, note: kp.note, walletId: kp.walletId, toWalletId: kp.toWalletId, memberId: kp.memberId });
      } else {
        if (!kp.catId) throw err('err_category');
        var data = { type: kp.type, amount: amount, catId: kp.catId, note: kp.note, date: kp.date, walletId: kp.walletId, memberId: kp.memberId };
        // same id per open sheet: if a previous attempt already added it in memory, update instead of duplicating
        if (isNew && !find(state.tx, kp.id)) Core.addTx(state, Object.assign({ id: kp.id }, data));
        else Core.updateTx(state, kp.id, data);
      }
      if (kp.walletId) state.settings.lastWalletId = kp.walletId;
      var st = persist();
      if (st === 'ok') {
        ok = true;
        var id = kp.id;
        vibrate(15);
        closeSheet();
        render();
        toast(isNew ? t('saved_x', { x: money(amount) }) : t('updated'), null, isNew ? { label: t('undo'), fn: function () { undoAdd(id); } } : null);
      }
    } catch (e) { handleErr(e); }
    kp.busy = false;
    if (!ok && btn) btn.disabled = false;
  }
  function undoAdd(id) { act(function () { return Core.deleteTx(state, id); }, t('undone')); }
  function quickPick(p) {
    if (kp.busy) return;
    kp.busy = true;
    var id = kp.id; // reuse the sheet's id: a second tap finds it and does nothing
    try {
      if (find(state.tx, id)) { kp.busy = false; return; }
      Core.addTx(state, { id: id, type: p.type, amount: p.amount, catId: p.catId, date: today, walletId: kp.walletId, memberId: kp.memberId });
      var st = persist();
      if (st === 'ok') {
        vibrate(15);
        closeSheet();
        render();
        var c = cat(p.catId);
        toast(t('added_x', { c: catName(c), a: money(p.amount) }), null, { label: t('undo'), fn: function () { undoAdd(id); } });
      } else if (st === 'fail') {
        Core.deleteTx(state, id); // keep the sheet open and consistent; user can retry
      }
    } catch (e) { handleErr(e); }
    kp.busy = false;
  }
  function kpDelete() {
    var x = find(state.tx, kp.editId);
    if (!x) { closeSheet(); return; }
    var snap = JSON.parse(JSON.stringify(x));
    var r = act(function () { return Core.deleteTx(state, x.id); }, null);
    if (!r) return;
    closeSheet();
    toast(t('deleted'), null, { label: t('undo'), fn: function () {
      act(function () {
        // restore the exact record (same id, created, recurringId, wallets)
        if (!find(state.tx, snap.id)) state.tx.push(snap);
      }, t('undone'));
    } });
  }
  function onKeyDown(e) {
    if (e.key === 'Escape' && openSheetEl) { e.preventDefault(); closeSheet(); return; }
    if (openSheetEl) trapFocus(e);
    if (!kp.open || openSheetEl !== $('sheet-add') || e.ctrlKey || e.metaKey || e.altKey) return;
    var tag = (e.target && e.target.tagName) || '';
    if (/^(INPUT|TEXTAREA|SELECT)$/.test(tag)) return;
    var k = e.key, code = k && k.length === 1 ? k.charCodeAt(0) : 0;
    var map = null;
    if (/^[0-9]$/.test(k)) map = k;
    else if (code >= 0x0660 && code <= 0x0669) map = String(code - 0x0660); // Arabic-Indic digits
    else if (code >= 0x06F0 && code <= 0x06F9) map = String(code - 0x06F0); // Persian digits
    else if (k === '.' || k === ',' || k === '٫' || k === 'Decimal') map = '.';
    else if (k === '+') map = '+';
    else if (k === '-' || k === '−') map = '-';
    else if (k === '*' || k === 'x' || k === 'X' || k === '×') map = '*';
    else if (k === '/' || k === '÷') map = '/';
    else if (k === 'Backspace') map = 'back';
    else if (k === 'Delete' || k === 'c' || k === 'C') map = 'clear';
    else if (k === '=') map = '=';
    else if (k === 'Enter') { if (e.target && e.target.tagName === 'BUTTON') return; e.preventDefault(); kpSave(); return; }
    if (map) { e.preventDefault(); kpPress(map); }
  }
  function trapFocus(e) {
    if (e.key !== 'Tab') return;
    var els = Array.prototype.filter.call(openSheetEl.querySelectorAll('button, [href], input, select, textarea, [tabindex]:not([tabindex="-1"])'),
      function (x) { return !x.disabled && x.offsetParent !== null; });
    if (!els.length) return;
    var first = els[0], last = els[els.length - 1];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    else if (!openSheetEl.contains(document.activeElement)) { e.preventDefault(); first.focus(); }
  }

  // ------------------------------------------------------------------ onboarding & recovery
  function obShell(children) {
    var el = clear($('onboarding'));
    el.hidden = false;
    document.body.classList.add('ob-on');
    ['home', 'tx', 'wallets', 'goals', 'more'].forEach(function (v) { $('view-' + v).hidden = true; });
    el.appendChild(h('div', { class: 'ob-inner' }, children));
  }
  function obDots() {
    return h('div', { class: 'ob-dots', 'aria-hidden': 'true' }, [0, 1, 2, 3].map(function (i) { return h('span', { class: i === ob.step ? 'on' : '' }); }));
  }
  function obNav(nextLabel, onNext, extra) {
    return h('div', { class: 'ob-nav' },
      ob.step > 0 ? h('button', { type: 'button', class: 'btn ghost', text: t('back'), onclick: function () { ob.step--; render(); } }) : h('span'),
      extra || null,
      nextLabel ? h('button', { type: nextLabel.submit ? 'submit' : 'button', class: 'btn primary', text: nextLabel.text, onclick: onNext }) : null);
  }
  function renderOnboarding() {
    var s = ob.step;
    if (s === 0) {
      obShell([obDots(),
        h('div', { class: 'ob-logo', 'aria-hidden': 'true' }, h('img', { src: 'icon.svg', alt: '', width: 72, height: 72 })),
        h('h1', { class: 'ob-title', text: t('welcome_title') }),
        h('p', { class: 'ob-sub', text: t('welcome_sub') }),
        h('p', { class: 'field-label', text: t('choose_language') }),
        h('div', { class: 'ob-choices' }, [['ar', 'العربية', 'واجهة عربية'], ['en', 'English', 'English interface']].map(function (o) {
          return h('button', { type: 'button', class: 'choice' + (lang() === o[0] ? ' selected' : ''), 'aria-pressed': String(lang() === o[0]), lang: o[0],
            onclick: function () { setLang(o[0]); render(); } }, h('strong', { text: o[1] }), h('span', { text: o[2] }));
        })),
        obNav({ text: t('next') }, function () { ob.step = 1; render(); })]);
    } else if (s === 1) {
      obShell([obDots(),
        h('h1', { class: 'ob-title', text: t('choose_currency') }),
        h('p', { class: 'ob-sub', text: t('currency_sub') }),
        h('div', { class: 'ob-choices', role: 'radiogroup' }, CURRENCIES.map(function (c) {
          return h('button', { type: 'button', role: 'radio', 'aria-checked': String(ob.currency === c), class: 'choice row' + (ob.currency === c ? ' selected' : ''),
            onclick: function () { ob.currency = c; state.settings.currency = c; nfCache = {}; render(); } },
            h('strong', { dir: 'ltr', text: c }), h('span', { text: t('cur_' + c) }));
        })),
        obNav({ text: t('next') }, function () { ob.step = 2; render(); })]);
    } else if (s === 2) {
      var dayNum = Number(today.slice(8, 10));
      var form = h('form', { class: 'ob-form', novalidate: true },
        h('h1', { class: 'ob-title', text: t('salary_q') }),
        h('p', { class: 'ob-sub', text: t('salary_sub') }),
        field(t('monthly_salary'), amountInput('salary', ob.salary, { placeholder: t('optional') })),
        field(t('payday'), select('payday', dayOptions('monthly'), ob.payday, { onchange: function (e) { ob.payday = Number(e.target.value); ob.salary = val(form, 'salary'); render(); } }), t('payday_hint')),
        ob.payday < dayNum ? h('label', { class: 'check' }, h('input', { type: 'checkbox', name: 'received', checked: ob.received, onchange: function (e) { ob.received = e.target.checked; } }),
          h('span', { text: t('salary_received') })) : null,
        obNav({ text: t('next'), submit: true }, null, h('button', { type: 'button', class: 'btn ghost', text: t('skip'), onclick: function () { ob.salary = ''; ob.step = 3; render(); } })));
      form.addEventListener('submit', function (e) {
        e.preventDefault();
        var raw = val(form, 'salary');
        if (raw) { try { readAmount(raw); } catch (x) { handleErr(x); return; } }
        ob.salary = raw;
        ob.step = 3;
        render();
      });
      obShell([obDots(), form]);
    } else {
      obShell([obDots(),
        h('div', { class: 'ob-logo', 'aria-hidden': 'true', text: '🎉' }),
        h('h1', { class: 'ob-title', text: t('ready_title') }),
        h('ul', { class: 'ob-tips' }, ['tip_1', 'tip_2', 'tip_3', 'tip_4'].map(function (k) { return h('li', { text: t(k) }); })),
        h('button', { type: 'button', class: 'btn primary block big', text: t('start'), onclick: function (e) { e.currentTarget.disabled = true; finishOnboarding(false); } }),
        h('button', { type: 'button', class: 'btn ghost block', text: t('try_demo'), onclick: function (e) { e.currentTarget.disabled = true; finishOnboarding(true); } }),
        h('div', { class: 'ob-nav' }, h('button', { type: 'button', class: 'btn ghost', text: t('back'), onclick: function () { ob.step = 2; render(); } }))]);
    }
  }
  function finishOnboarding(withDemo) {
    var l = lang();
    var r = onCopy(function (draft) {
      draft.settings.lang = l;
      draft.settings.currency = ob.currency;
      // default records were created before the language was chosen: give them names in the chosen language
      var names = l === 'en' ? { w_cash: 'Cash', w_bank: 'Bank', m_me: 'Me' } : { w_cash: 'نقدي', w_bank: 'البنك', m_me: 'أنا' };
      ['w_cash', 'w_bank'].forEach(function (id) { if (find(draft.wallets, id)) Core.updateWallet(draft, id, { name: names[id] }); });
      if (find(draft.settings.members, 'm_me')) Core.renameMember(draft, 'm_me', names.m_me);
      if (withDemo) {
        Core.loadDemo(draft, today);
      } else if (ob.salary) {
        var amount = Core.parseAmount(ob.salary, ob.currency);
        var salaryCat = find(draft.categories, 'cat_salary') || draft.categories.filter(function (c) { return c.type === 'income'; })[0];
        var bank = (draft.wallets || []).filter(function (w) { return w.kind === 'bank' && !w.archived; })[0];
        var rec = Core.addRecurring(draft, { type: 'income', amount: amount, catId: salaryCat && salaryCat.id, freq: 'monthly', day: ob.payday,
          note: t('salary'), walletId: bank ? bank.id : undefined }, today);
        var dayNum = Number(today.slice(8, 10));
        if (ob.received && ob.payday < dayNum && rec && rec.id) {
          var date = today.slice(0, 8) + (ob.payday < 10 ? '0' : '') + ob.payday;
          var tx = Core.addTx(draft, { id: 'rec_' + rec.id + '_' + date, type: 'income', amount: amount, catId: salaryCat.id, note: t('salary'), date: date,
            walletId: bank ? bank.id : undefined, recurringId: rec.id });
          if (tx && !tx.recurringId) tx.recurringId = rec.id;
        }
      }
      draft.settings.lang = l;
      draft.settings.onboarded = true;
      Core.postDueRecurring(draft, today);
    });
    if (!r) { render(); return; }
    view = 'home'; month = monthStart(today);
    render();
    toast(withDemo ? t('demo_loaded') : t('welcome_toast'));
  }
  function renderRecovery() {
    obShell([
      h('div', { class: 'ob-logo', 'aria-hidden': 'true', text: '🛟' }),
      h('h1', { class: 'ob-title', text: t('recovery_title') }),
      h('p', { class: 'ob-sub', text: t('recovery_body') }),
      recovery.key ? h('p', { class: 'muted small', dir: 'ltr', text: recovery.key }) : h('p', { class: 'muted small', text: t('recovery_no_copy') }),
      fileButton(t('restore_backup'), function (text) {
        var base = freshState();
        base.settings.lang = lang();
        var res = Core.importJSON(base, text); // throws err_backup on a bad file; nothing is written
        base.settings.onboarded = true;
        var before = state;
        state = base;
        if (persist() !== 'ok') { state = before; return; }
        render();
        toast(t('backup_restored', countParams(res)));
      }),
      h('button', { type: 'button', class: 'btn ghost block', text: t('download_damaged'), onclick: function () { download('wafra-damaged-' + today + '.txt', recovery.raw || '', 'text/plain'); } }),
      confirmBtn(t('start_fresh'), 'danger block', function () {
        state = freshState();
        state.settings.lang = lang();
        if (persist() === 'ok') render();
      })
    ]);
    // primary action styling for the restore button
    var fb = $('onboarding').querySelector('.file-btn');
    if (fb) fb.className = 'btn primary block file-btn';
  }

  // ------------------------------------------------------------------ recurring & lifecycle
  function runRecurring() {
    var posted;
    try { posted = Core.postDueRecurring(state, today); } catch (e) { handleErr(e); return; }
    if (posted && posted.length) {
      if (persist() === 'ok') toast(t('recurring_posted', { n: posted.length }));
    }
  }
  function onVisible() {
    if (document.visibilityState !== 'visible' || recovery) return;
    var now = Core.todayISO();
    if (now !== today) {
      if (month === monthStart(today)) month = monthStart(now);
      today = now;
    }
    // pick up changes another tab made while we were hidden
    var raw = readStore();
    if (raw !== null && raw !== lastRaw) adoptExternal(raw);
    if (state.settings.onboarded) runRecurring();
    render();
  }
  function onStorage(e) {
    if (e.key !== KEY) return;
    if (e.newValue == null) { // cleared in another tab
      lastRaw = null;
      state = freshState();
      render();
      return;
    }
    if (e.newValue === lastRaw) return;
    if (adoptExternal(e.newValue)) toast(t('synced_other_tab'));
  }

  // ------------------------------------------------------------------ init
  function init() {
    if (!Core) { document.body.textContent = 'Wafra: core.js failed to load.'; return; }
    loadState();
    applyLang();
    document.addEventListener('click', function (e) {
      var a = e.target.closest ? e.target.closest('[data-action]') : null;
      if (!a) return;
      var act2 = a.getAttribute('data-action');
      if (act2 === 'tab') { closeSheet(); setView(a.getAttribute('data-tab')); }
      else if (act2 === 'open-add') openKeypad();
      else if (act2 === 'close-sheet') closeSheet();
    });
    document.addEventListener('keydown', onKeyDown);
    document.addEventListener('visibilitychange', onVisible);
    window.addEventListener('storage', onStorage);
    var posted = 0;
    if (!recovery && state.settings.onboarded) {
      try { posted = (Core.postDueRecurring(state, today) || []).length; } catch (e) { handleErr(e); }
      if (posted > 0 && persist() !== 'ok') posted = 0;
    }
    render();
    if (posted > 0) toast(t('recurring_posted', { n: posted }));
    watchServiceWorker();
    var wantsAdd = false;
    try { wantsAdd = new URLSearchParams(location.search).get('add') === '1'; } catch (e) { wantsAdd = /[?&]add=1(&|$)/.test(location.search); }
    if (wantsAdd && window.history && history.replaceState) history.replaceState(null, '', location.pathname + location.hash);
    if (!recovery && state.settings.onboarded && (wantsAdd || state.settings.openOnKeypad !== false)) openKeypad();
  }
  function watchServiceWorker() {
    if (!('serviceWorker' in navigator)) return;
    var hadController = !!navigator.serviceWorker.controller;
    navigator.serviceWorker.addEventListener('controllerchange', function () {
      if (!hadController) { hadController = true; return; } // first install, not an update
      toast(t('update_ready'), null, { label: t('reload'), fn: function () { location.reload(); } });
    });
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
})();
