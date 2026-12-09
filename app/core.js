/*
 * Wafra | وفرة: core domain logic, state v2 (pure: no DOM, no localStorage, no eval).
 * UMD: `module.exports` in Node, `self.Core` / `window.Core` in the browser. ES2019 only.
 *
 * ERROR CODES (thrown as `new Core.DomainError(code)`; `err.code` is an i18n key; some carry `err.detail`):
 *   err_amount            amount malformed, not > 0, excess precision for the currency, or out of range
 *   err_type              type is not 'expense' | 'income' (or a transfer/non-transfer type switch)
 *   err_category          category id unknown, or its type does not match the tx type
 *   err_date              date is not a valid 'YYYY-MM-DD'
 *   err_not_found         tx / recurring / asset / loan / member id does not exist
 *   err_recurring         invalid recurring definition (freq, day, remainingCount, goalId)
 *   err_goal              invalid goal (empty name, target <= 0, bad deadline) or unknown goal id
 *   err_withdraw_exceeds  withdrawing more than the goal currently holds
 *   err_wallet            unknown wallet, invalid wallet data, transfer to the same wallet, archiving the last wallet
 *   err_member            empty member name / unknown member id / removing the last member
 *   err_debt              invalid debt (empty person, bad direction) or unknown debt id
 *   err_overpay           debt payment larger than the outstanding amount (or the debt is closed)
 *   err_asset             invalid asset (kind, grams, karat, value)
 *   err_loan              invalid installment loan (name, monthlyPayment, totalMonths, startDate)
 *   err_expr              calculator expression could not be evaluated (syntax, ÷0)
 *   err_backup            importJSON()/mergeHousehold() payload invalid; state is left untouched
 *   err_tombstone_conflict importJSON() of a native (.NET) file whose deletion (tombstone) would remove a record that
 *                         other data on this device still uses (e.g. a wallet with transactions); state is left untouched
 *   err_merge_version     mergeHousehold() of a file from the .NET app (it carries a hashSchema / envelope version 3):
 *                         the two apps resolve equal-version conflicts differently, so they must not merge; restore is fine
 *   err_currency          backup/household file uses another currency than this device (both have data)
 *
 * TODAY BRIEFING titleKeys (also i18n keys; params documented at todayBriefing()):
 *   brief_safe, brief_bill_today, brief_bill_tomorrow, brief_bill_soon,
 *   brief_debt_lent_overdue, brief_debt_lent_due, brief_debt_borrowed_overdue, brief_debt_borrowed_due,
 *   brief_budget_over, brief_budget_near, brief_goal_behind, brief_posted
 *
 * Conventions:
 *   - Dates are local calendar dates 'YYYY-MM-DD'. Date math is done on Y/M/D integers via
 *     Date.UTC + getUTC* (timezone-free); todayISO() reads LOCAL getters. toISOString() is used
 *     only for `created`/`exported` timestamps, never to derive a calendar date.
 *   - Stored amounts are numbers in major units rounded to the currency's decimals. Every sum or
 *     difference is computed in integer minor units (toMinor/fromMinor: ×1000 JOD, ×100 USD).
 *   - String amounts are parsed strictly by parseAmount (Arabic-Indic/Persian digits, ٫ decimal,
 *     ٬ or , thousands); numeric amounts (e.g. from evalExpr) are rounded to the currency.
 *   - Default categories/wallets/member have stable ids (cat_food, w_cash, m_me, ...) so backups
 *     and household files from different devices merge cleanly. Everything else uses uid().
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.Core = factory();
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  // ================================================================ errors & constants
  function DomainError(code, detail) {
    var e = new Error(code);
    Object.setPrototypeOf(e, DomainError.prototype);
    e.name = 'DomainError';
    e.code = code;
    if (detail !== undefined) e.detail = detail;
    return e;
  }
  DomainError.prototype = Object.create(Error.prototype);
  DomainError.prototype.constructor = DomainError;
  function fail(code, detail) { throw new DomainError(code, detail); }

  var ERROR_CODES = ['err_amount', 'err_type', 'err_category', 'err_date', 'err_not_found', 'err_recurring',
    'err_goal', 'err_withdraw_exceeds', 'err_wallet', 'err_member', 'err_debt', 'err_overpay', 'err_asset',
    'err_loan', 'err_expr', 'err_backup', 'err_currency', 'err_merge_version', 'err_tombstone_conflict'];
  var BRIEFING_KEYS = ['brief_safe', 'brief_bill_today', 'brief_bill_tomorrow', 'brief_bill_soon',
    'brief_debt_lent_overdue', 'brief_debt_lent_due', 'brief_debt_borrowed_overdue', 'brief_debt_borrowed_due',
    'brief_budget_over', 'brief_budget_near', 'brief_goal_behind', 'brief_posted'];

  var STATE_VERSION = 2;
  /** Backup envelope versions this reader restores: 1–2 (this prototype) and 3 (.NET app, W56: carries hashSchema). */
  var ENVELOPE_VERSION = 3;
  var MAX_AMOUNT = 1e9;
  var MAX_TEXT = 200;
  var THREE_DP = { JOD: 1, KWD: 1, BHD: 1, OMR: 1 };
  var CURRENCIES = ['JOD', 'USD', 'EGP', 'SAR', 'AED'];
  var TX_TYPES = { expense: 1, income: 1 };
  var WALLET_KINDS = { cash: 1, bank: 1, ewallet: 1, card: 1 };
  var ASSET_KINDS = { gold: 1, property: 1, vehicle: 1, other: 1 };
  var KARATS = { 24: 1, 21: 1, 18: 1 };

  // ================================================================ ids
  var uidCounter = 0;
  function uid() {
    var rnd;
    var c = (typeof crypto !== 'undefined' && crypto && crypto.getRandomValues) ? crypto : null;
    if (c) { var a = new Uint32Array(2); c.getRandomValues(a); rnd = a[0].toString(36) + a[1].toString(36); }
    else rnd = Math.random().toString(36).slice(2) + Math.random().toString(36).slice(2);
    uidCounter = (uidCounter + 1) % 1679616;
    return Date.now().toString(36) + uidCounter.toString(36) + rnd.slice(0, 8);
  }

  // ================================================================ dates
  function pad2(n) { return (n < 10 ? '0' : '') + n; }
  function fmt(y, m, d) { return String(y).padStart(4, '0') + '-' + pad2(m) + '-' + pad2(d); }
  function daysInMonth(y, m) { return new Date(Date.UTC(y, m, 0)).getUTCDate(); } // m = 1..12
  function parseISO(iso) {
    if (typeof iso !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(iso)) return null;
    var y = +iso.slice(0, 4), m = +iso.slice(5, 7), d = +iso.slice(8, 10);
    if (m < 1 || m > 12 || d < 1 || d > daysInMonth(y, m)) return null;
    return { y: y, m: m, d: d };
  }
  function isISODate(iso) { return parseISO(iso) !== null; }
  function req(iso) { var p = parseISO(iso); if (!p) fail('err_date'); return p; }

  /** Local calendar date of `date` (Date | timestamp | ISO timestamp; default now). */
  function todayISO(date) {
    var dt = date instanceof Date ? date : (date !== undefined ? new Date(date) : new Date());
    if (isNaN(dt.getTime())) fail('err_date');
    return fmt(dt.getFullYear(), dt.getMonth() + 1, dt.getDate());
  }
  function addDays(iso, n) {
    var p = req(iso);
    var t = new Date(Date.UTC(p.y, p.m - 1, p.d + (n | 0)));
    return fmt(t.getUTCFullYear(), t.getUTCMonth() + 1, t.getUTCDate());
  }
  /** Calendar months with end-of-month clamping (Jan 31 + 1 → Feb 28/29). */
  function addMonths(iso, n) {
    var p = req(iso);
    var idx = p.y * 12 + (p.m - 1) + (n | 0);
    var y = Math.floor(idx / 12), m = idx - y * 12 + 1;
    return fmt(y, m, Math.min(p.d, daysInMonth(y, m)));
  }
  function dayOfWeek(iso) { var p = req(iso); return new Date(Date.UTC(p.y, p.m - 1, p.d)).getUTCDay(); } // 0 = Sunday
  function daysBetween(a, b) { // b − a
    var pa = req(a), pb = req(b);
    return Math.round((Date.UTC(pb.y, pb.m - 1, pb.d) - Date.UTC(pa.y, pa.m - 1, pa.d)) / 86400000);
  }
  function monthRange(iso) { var p = req(iso); return { from: fmt(p.y, p.m, 1), to: fmt(p.y, p.m, daysInMonth(p.y, p.m)) }; }
  function localNoonStamp(iso) { var p = req(iso); return new Date(p.y, p.m - 1, p.d, 12).toISOString(); }

  // ================================================================ money (integer minor units)
  function decimals(currency) { return THREE_DP[String(currency || 'JOD').toUpperCase()] ? 3 : 2; }
  function toMinor(n, currency) {
    var x = Number(n);
    if (!isFinite(x)) return NaN;
    var d = decimals(currency), a = Math.abs(x), s = String(a);
    var m = s.indexOf('e') >= 0 ? Math.round(a * Math.pow(10, d)) : Math.round(Number(s + 'e' + d));
    return x < 0 ? -m : m;
  }
  function fromMinor(m, currency) { var r = m / Math.pow(10, decimals(currency)); return r === 0 ? 0 : r; }
  /** Round half away from zero to the currency's decimals (3 for JOD/KWD/BHD/OMR, else 2). */
  function round(n, currency) { var m = toMinor(n, currency); return isFinite(m) ? fromMinor(m, currency) : NaN; }
  /** Exact sum of amounts, done in minor units. */
  function sumAmounts(list, currency) {
    var t = 0;
    for (var i = 0; i < list.length; i++) t += toMinor(list[i], currency);
    return fromMinor(t, currency);
  }

  function normalizeDigits(s) {
    return String(s)
      .replace(/[٠-٩]/g, function (c) { return String(c.charCodeAt(0) - 0x0660); })
      .replace(/[۰-۹]/g, function (c) { return String(c.charCodeAt(0) - 0x06F0); })
      .replace(/٫/g, '.').replace(/٬/g, ',')
      .replace(/[\s  ‎‏؜]/g, '');
  }
  var NUM_RE = /^(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d*)?$|^\.\d+$/;
  /**
   * parseAmount(input, currency = 'JOD') → non-negative number rounded to the currency, or throws err_amount.
   * Strings: Latin / Arabic-Indic ٠-٩ / Persian ۰-۹ digits, decimal '.' or '٫', thousands ',' or '٬'
   * (groups of 3 only, so '1,5' is rejected rather than guessed). More significant decimals than the
   * currency allows → err_amount (trailing zeros are fine). Numbers: rounded to the currency.
   */
  function parseAmount(input, currency) {
    var n;
    if (typeof input === 'number') n = input;
    else if (typeof input === 'string') {
      var s = normalizeDigits(input);
      if (!NUM_RE.test(s)) fail('err_amount');
      s = s.replace(/,/g, '');
      var dot = s.indexOf('.');
      if (dot >= 0 && s.slice(dot + 1).replace(/0+$/, '').length > decimals(currency)) fail('err_amount');
      n = parseFloat(s.charAt(s.length - 1) === '.' ? s + '0' : s);
    } else fail('err_amount');
    if (!isFinite(n) || n < 0 || n > MAX_AMOUNT) fail('err_amount');
    return round(n, currency);
  }
  function parseSigned(input, currency) {
    if (typeof input === 'string') {
      var s = input.trim();
      if (/^[-−]/.test(s)) return -parseAmount(s.slice(1), currency);
      return parseAmount(s, currency);
    }
    if (typeof input === 'number' && input < 0) return -parseAmount(-input, currency);
    return parseAmount(input, currency);
  }

  /**
   * Safe calculator: + − × ÷ (also - * / and – ), parentheses, unary ±, decimals, Arabic digits.
   * Precedence: × ÷ before + −, left-associative. No eval/Function. Throws err_expr.
   * Result is cleaned to 12 significant digits (0.1+0.2 → 0.3).
   */
  function evalExpr(str) {
    if (typeof str !== 'string' && typeof str !== 'number') fail('err_expr');
    var s = normalizeDigits(str);
    if (!s || s.length > 200) fail('err_expr');
    var toks = [], i = 0;
    while (i < s.length) {
      var ch = s.charAt(i);
      if (/[0-9.,]/.test(ch)) {
        var j = i;
        while (j < s.length && /[0-9.,]/.test(s.charAt(j))) j++;
        var raw = s.slice(i, j);
        if (!NUM_RE.test(raw)) fail('err_expr');
        var cleaned = raw.replace(/,/g, '');
        toks.push({ t: 'n', v: parseFloat(cleaned.charAt(cleaned.length - 1) === '.' ? cleaned + '0' : cleaned) });
        i = j; continue;
      }
      var op = { '+': '+', '-': '-', '−': '-', '–': '-', '*': '*', '×': '*', '/': '/', '÷': '/', '(': '(', ')': ')' }[ch];
      if (!op) fail('err_expr');
      toks.push({ t: op }); i++;
    }
    var pos = 0;
    function peek() { return toks[pos] ? toks[pos].t : null; }
    function expr() {
      var v = term();
      while (peek() === '+' || peek() === '-') { var o = toks[pos++].t; var r = term(); v = o === '+' ? v + r : v - r; }
      return v;
    }
    function term() {
      var v = factor();
      while (peek() === '*' || peek() === '/') {
        var o = toks[pos++].t; var r = factor();
        if (o === '/') { if (r === 0) fail('err_expr'); v = v / r; } else v = v * r;
      }
      return v;
    }
    function factor() {
      var p = peek();
      if (p === '-') { pos++; return -factor(); }
      if (p === '+') { pos++; return factor(); }
      if (p === 'n') return toks[pos++].v;
      if (p === '(') { pos++; var v = expr(); if (peek() !== ')') fail('err_expr'); pos++; return v; }
      fail('err_expr');
    }
    var out = expr();
    if (pos !== toks.length || !isFinite(out)) fail('err_expr');
    out = parseFloat(out.toPrecision(12));
    return out === 0 ? 0 : out;
  }

  function cur(state) { return (state && state.settings && state.settings.currency) || 'JOD'; }
  function money(state, amount) { var a = parseAmount(amount, cur(state)); if (!(a > 0)) fail('err_amount'); return a; }
  function cleanText(t) { return t == null ? '' : String(t).trim().slice(0, MAX_TEXT); }
  function nowStamp() { return new Date().toISOString(); }
  function clone(x) { return JSON.parse(JSON.stringify(x)); }

  // ================================================================ state & migration
  var DEFAULT_CATEGORIES = [
    ['cat_food', 'expense', 'Food', 'طعام', '🍔', 'daily'],
    ['cat_fastfood', 'expense', 'Fast food', 'وجبات سريعة', '🍟', 'daily'],
    ['cat_coffee', 'expense', 'Coffee', 'قهوة', '☕', 'daily'],
    ['cat_groceries', 'expense', 'Groceries', 'البقالة', '🛒', 'daily'],
    ['cat_transport', 'expense', 'Transport', 'مواصلات', '🚗', 'daily'],
    ['cat_bills', 'expense', 'Bills', 'فواتير', '💡', 'monthly'],
    ['cat_rent', 'expense', 'Rent', 'إيجار', '🏠', 'monthly'],
    ['cat_loan', 'expense', 'Loan installment', 'قسط القرض', '🏦', 'monthly'],
    ['cat_subs', 'expense', 'Subscriptions', 'اشتراكات', '📺', 'monthly'],
    ['cat_shopping', 'expense', 'Shopping', 'تسوّق', '🛍️', 'daily'],
    ['cat_health', 'expense', 'Health', 'صحة', '💊', 'daily'],
    ['cat_family', 'expense', 'Family', 'العائلة', '👨‍👩‍👧', 'daily'],
    ['cat_entertainment', 'expense', 'Entertainment', 'ترفيه', '🎉', 'daily'],
    ['cat_other', 'expense', 'Other', 'أخرى', '📦', 'daily'],
    ['cat_salary', 'income', 'Salary', 'الراتب', '💼', 'monthly'],
    ['cat_side', 'income', 'Side income', 'دخل إضافي', '💵', 'daily'],
    ['cat_gift', 'income', 'Gift', 'هدية', '🎁', 'daily']
  ];
  var DEFAULT_KIND = {};
  DEFAULT_CATEGORIES.forEach(function (c) { DEFAULT_KIND[c[0]] = c[5]; });
  function defaultCategories() {
    return DEFAULT_CATEGORIES.map(function (c) {
      return { id: c[0], type: c[1], name: { en: c[2], ar: c[3] }, icon: c[4], budget: 0, kind: c[5], archived: false };
    });
  }
  function defaultWallets(lang) {
    var ar = lang !== 'en';
    return [
      { id: 'w_cash', name: ar ? 'نقدي' : 'Cash', kind: 'cash', openingBalance: 0, icon: '💵', archived: false },
      { id: 'w_bank', name: ar ? 'البنك' : 'Bank', kind: 'bank', openingBalance: 0, icon: '🏦', archived: false }
    ];
  }
  function defaultState(lang) {
    var l = lang === 'en' ? 'en' : 'ar';
    return {
      version: STATE_VERSION,
      settings: { lang: l, currency: 'JOD', onboarded: false,
        members: [{ id: 'm_me', name: l === 'ar' ? 'أنا' : 'Me' }], currentMemberId: 'm_me',
        goldPrices: { 24: 0, 21: 0, 18: 0 }, goldPricesUpdated: '', openOnKeypad: true },
      categories: defaultCategories(), wallets: defaultWallets(l),
      tx: [], recurring: [], goals: [], goalTx: [], debts: [], debtPayments: [], loans: [], assets: []
    };
  }
  var COLLECTIONS = ['categories', 'wallets', 'tx', 'recurring', 'goals', 'goalTx', 'debts', 'debtPayments', 'loans', 'assets'];

  /** Settings/root keys written by the retired Pro tier; dropped on load and import (same list as the .NET core). */
  var LEGACY_PRO_KEYS = ['proCode', 'pro', 'isPro', 'proLicense', 'license', 'licenseKey', 'proUntil', 'entitlement'];
  /** v1 → v2 (and repair of missing fields). Idempotent; mutates and returns state. */
  function migrateInto(state, addDefaults) {
    var lang = state.settings && state.settings.lang === 'en' ? 'en' : 'ar';
    var d = defaultState(lang);
    var s = state.settings = Object.assign({}, d.settings, state.settings || {});
    if (!Array.isArray(s.members) || !s.members.length) s.members = d.settings.members;
    if (!findById(s.members, s.currentMemberId)) s.currentMemberId = s.members[0].id;
    s.goldPrices = Object.assign({ 24: 0, 21: 0, 18: 0 }, s.goldPrices || {});
    LEGACY_PRO_KEYS.forEach(function (k) { delete s[k]; delete state[k]; }); // Wafra is free: old Pro unlocks mean nothing
    COLLECTIONS.forEach(function (k) { if (!Array.isArray(state[k])) state[k] = []; });
    if (addDefaults) {
      d.categories.forEach(function (c) { if (!findById(state.categories, c.id)) state.categories.push(c); });
      if (!state.wallets.length) state.wallets = d.wallets;
    }
    var firstWallet = state.wallets.length ? state.wallets[0].id : 'w_cash';
    var cashId = findById(state.wallets, 'w_cash') || !addDefaults ? 'w_cash' : firstWallet;
    state.categories.forEach(function (c) {
      if (c.kind !== 'daily' && c.kind !== 'monthly') c.kind = DEFAULT_KIND[c.id] || 'daily';
      if (typeof c.budget !== 'number') c.budget = 0;
      if (typeof c.archived !== 'boolean') c.archived = false;
    });
    state.wallets.forEach(function (w) {
      if (typeof w.openingBalance !== 'number') w.openingBalance = 0;
      if (typeof w.archived !== 'boolean') w.archived = false;
    });
    state.tx.forEach(function (t) {
      if (!t.walletId) t.walletId = cashId;
      if (!t.memberId) t.memberId = s.currentMemberId;
      if (t.type === 'transfer') t.catId = null;
    });
    state.recurring.forEach(function (r) {
      if (!r.walletId) r.walletId = cashId;
      if (r.kind !== 'goal') r.kind = 'tx';
      if (r.remainingCount === undefined) r.remainingCount = null;
      if (typeof r.active !== 'boolean') r.active = true;
    });
    state.version = STATE_VERSION;
    return state;
  }
  function migrate(state) {
    if (!state || typeof state !== 'object') return defaultState('ar');
    return migrateInto(state, true);
  }

  function findById(arr, id) { for (var i = 0; i < arr.length; i++) if (arr[i].id === id) return arr[i]; return null; }
  function indexById(arr, id) { for (var i = 0; i < arr.length; i++) if (arr[i].id === id) return i; return -1; }
  function getCategory(state, catId) { return findById(state.categories, catId); }
  function getWallet(state, id) { return findById(state.wallets, id); }
  function categoryName(state, catId, lang) {
    var c = getCategory(state, catId);
    if (!c) return '';
    var l = lang || (state.settings && state.settings.lang) || 'ar';
    return typeof c.name === 'string' ? c.name : (c.name[l] || c.name.en || c.name.ar || '');
  }
  function checkTypeCat(state, type, catId) {
    if (!TX_TYPES[type]) fail('err_type');
    var c = getCategory(state, catId);
    if (!c || c.type !== type) fail('err_category');
  }
  function walletOrDefault(state, walletId) {
    if (walletId == null || walletId === '') {
      var w = state.wallets.filter(function (x) { return !x.archived; })[0] || state.wallets[0];
      if (!w) fail('err_wallet');
      return w.id;
    }
    if (!getWallet(state, walletId)) fail('err_wallet');
    return walletId;
  }
  function memberOrDefault(state, memberId) {
    var id = memberId == null || memberId === '' ? state.settings.currentMemberId : memberId;
    if (!findById(state.settings.members, id)) fail('err_member');
    return id;
  }
  function setBudget(state, catId, amount) {
    var c = getCategory(state, catId);
    if (!c || c.type !== 'expense') fail('err_category');
    c.budget = parseAmount(amount, cur(state));
    return c;
  }

  // ================================================================ members
  function addMember(state, name) {
    var n = cleanText(name);
    if (!n) fail('err_member');
    var m = { id: uid(), name: n };
    state.settings.members.push(m);
    return m;
  }
  function renameMember(state, id, name) {
    var m = findById(state.settings.members, id);
    if (!m) fail('err_not_found');
    var n = cleanText(name);
    if (!n) fail('err_member');
    m.name = n;
    return m;
  }
  function setCurrentMember(state, id) {
    if (!findById(state.settings.members, id)) fail('err_member');
    state.settings.currentMemberId = id;
    return id;
  }

  // ================================================================ wallets
  function activeWallets(state) { return state.wallets.filter(function (w) { return !w.archived; }); }
  function addWallet(state, input) {
    input = input || {};
    var name = cleanText(input.name);
    var kind = input.kind || 'cash';
    if (!name || !WALLET_KINDS[kind]) fail('err_wallet');
    var w = { id: uid(), name: name, kind: kind,
      openingBalance: input.openingBalance == null || input.openingBalance === '' ? 0 : parseSigned(input.openingBalance, cur(state)),
      icon: input.icon || ({ cash: '💵', bank: '🏦', ewallet: '📱', card: '💳' })[kind], archived: false };
    state.wallets.push(w);
    return w;
  }
  function updateWallet(state, id, patch) {
    var w = getWallet(state, id);
    if (!w) fail('err_wallet');
    patch = patch || {};
    var next = {
      name: 'name' in patch ? cleanText(patch.name) : w.name,
      kind: 'kind' in patch ? patch.kind : w.kind,
      icon: 'icon' in patch ? (patch.icon || w.icon) : w.icon,
      openingBalance: 'openingBalance' in patch ? parseSigned(patch.openingBalance, cur(state)) : w.openingBalance
    };
    if (!next.name || !WALLET_KINDS[next.kind]) fail('err_wallet');
    Object.assign(w, next);
    return w;
  }
  /** archiveWallet(state, id, archived = true). Cannot archive the last active wallet. */
  function archiveWallet(state, id, archived) {
    var w = getWallet(state, id);
    if (!w) fail('err_wallet');
    var flag = archived === undefined ? true : !!archived;
    if (flag && !w.archived && activeWallets(state).length <= 1) fail('err_wallet');
    w.archived = flag;
    return w;
  }
  /**
   * opening + income − expense − transfers out + transfers in − goal deposits + goal withdrawals
   * − debt lent + repayments received + debt borrowed − repayments paid (rows with that walletId, date <= asOf).
   */
  function walletBalance(state, walletId, asOfIso) {
    var w = getWallet(state, walletId);
    if (!w) fail('err_wallet');
    var c = cur(state);
    var ok = function (d) { return !asOfIso || d <= asOfIso; };
    var m = toMinor(w.openingBalance || 0, c);
    state.tx.forEach(function (t) {
      if (!ok(t.date)) return;
      var a = toMinor(t.amount, c);
      if (t.type === 'transfer') {
        if (t.walletId === walletId) m -= a;
        if (t.toWalletId === walletId) m += a;
      } else if (t.walletId === walletId) m += t.type === 'income' ? a : -a;
    });
    state.goalTx.forEach(function (g) { if (g.walletId === walletId && ok(g.date)) m -= toMinor(g.amount, c); });
    var debtDir = {};
    state.debts.forEach(function (d) {
      debtDir[d.id] = d.direction;
      if (d.walletId === walletId && ok(d.date)) m += d.direction === 'lent' ? -toMinor(d.amount, c) : toMinor(d.amount, c);
    });
    state.debtPayments.forEach(function (p) {
      if (p.walletId !== walletId || !ok(p.date)) return;
      m += debtDir[p.debtId] === 'lent' ? toMinor(p.amount, c) : -toMinor(p.amount, c);
    });
    return fromMinor(m, c);
  }
  function addTransfer(state, input) {
    input = input || {};
    var from = input.fromWalletId, to = input.toWalletId;
    if (!getWallet(state, from) || !getWallet(state, to) || from === to) fail('err_wallet');
    if (input.id != null && findById(state.tx, input.id)) return null;
    var date = input.date || todayISO(); req(date);
    var tx = { id: input.id != null ? String(input.id) : uid(), type: 'transfer', amount: money(state, input.amount),
      catId: null, walletId: from, toWalletId: to, memberId: memberOrDefault(state, input.memberId),
      note: cleanText(input.note), date: date, created: nowStamp() };
    state.tx.push(tx);
    return tx;
  }

  // ================================================================ transactions
  /** addTx(state, {id?, type, amount, catId, note?, date?, walletId?, memberId?}). Same id twice → null. */
  function addTx(state, input) {
    input = input || {};
    if (input.id != null && findById(state.tx, input.id)) return null;
    if (input.type === 'transfer') return addTransfer(state, { id: input.id, fromWalletId: input.walletId,
      toWalletId: input.toWalletId, amount: input.amount, date: input.date, note: input.note, memberId: input.memberId });
    checkTypeCat(state, input.type, input.catId);
    var amount = money(state, input.amount);
    var date = input.date == null || input.date === '' ? todayISO() : input.date;
    req(date);
    var tx = { id: input.id != null ? String(input.id) : uid(), type: input.type, amount: amount, catId: input.catId,
      walletId: walletOrDefault(state, input.walletId), memberId: memberOrDefault(state, input.memberId),
      note: cleanText(input.note), date: date, created: nowStamp() };
    if (input.recurringId) tx.recurringId = input.recurringId;
    state.tx.push(tx);
    return tx;
  }
  function updateTx(state, id, patch) {
    var tx = findById(state.tx, id);
    if (!tx) fail('err_not_found');
    patch = patch || {};
    var type = 'type' in patch ? patch.type : tx.type;
    if ((type === 'transfer') !== (tx.type === 'transfer')) fail('err_type');
    var next = {
      type: type,
      amount: 'amount' in patch ? money(state, patch.amount) : tx.amount,
      date: 'date' in patch ? patch.date : tx.date,
      note: 'note' in patch ? cleanText(patch.note) : tx.note,
      walletId: 'walletId' in patch ? patch.walletId : tx.walletId,
      memberId: 'memberId' in patch ? memberOrDefault(state, patch.memberId) : tx.memberId
    };
    req(next.date);
    if (!getWallet(state, next.walletId)) fail('err_wallet');
    if (type === 'transfer') {
      next.toWalletId = 'toWalletId' in patch ? patch.toWalletId : tx.toWalletId;
      if (!getWallet(state, next.toWalletId) || next.toWalletId === next.walletId) fail('err_wallet');
    } else {
      next.catId = 'catId' in patch ? patch.catId : tx.catId;
      checkTypeCat(state, next.type, next.catId);
    }
    Object.assign(tx, next);
    return tx;
  }
  function deleteTx(state, id) {
    var i = indexById(state.tx, id);
    if (i < 0) return false;
    state.tx.splice(i, 1);
    return true;
  }

  // ================================================================ summaries
  /** Month figures, transfers excluded. pct = spent/budget×100 (1 dp) or null without budget. */
  function monthSummary(state, iso) {
    var r = monthRange(iso), c = cur(state);
    var income = 0, expense = 0, daily = 0, monthly = 0, spentBy = {}, byMem = {};
    state.tx.forEach(function (t) {
      if (t.date < r.from || t.date > r.to || t.type === 'transfer') return;
      var a = toMinor(t.amount, c);
      if (t.type === 'income') { income += a; return; }
      expense += a;
      spentBy[t.catId] = (spentBy[t.catId] || 0) + a;
      var cat = getCategory(state, t.catId);
      if (cat && cat.kind === 'monthly') monthly += a; else daily += a;
      var mid = t.memberId || state.settings.currentMemberId;
      byMem[mid] = (byMem[mid] || 0) + a;
    });
    var totalBudget = 0, byCategory = [];
    state.categories.forEach(function (cat) {
      if (cat.type !== 'expense') return;
      var budget = cat.archived ? 0 : toMinor(cat.budget || 0, c);
      totalBudget += budget;
      var spent = spentBy[cat.id] || 0;
      if (spent > 0 || budget > 0) byCategory.push({ catId: cat.id, spent: fromMinor(spent, c), budget: fromMinor(budget, c),
        pct: budget > 0 ? Math.round(spent / budget * 1000) / 10 : null });
    });
    byCategory.sort(function (a, b) { return b.spent - a.spent || b.budget - a.budget; });
    var byMember = Object.keys(byMem).map(function (k) { return { memberId: k, spent: fromMinor(byMem[k], c) }; })
      .sort(function (a, b) { return b.spent - a.spent; });
    return { from: r.from, to: r.to, income: fromMinor(income, c), expense: fromMinor(expense, c),
      net: fromMinor(income - expense, c), byCategory: byCategory, totalBudget: fromMinor(totalBudget, c),
      budgetLeft: fromMinor(totalBudget - expense, c), daily: { spent: fromMinor(daily, c) },
      monthly: { spent: fromMinor(monthly, c) }, byMember: byMember };
  }

  /** max(0, (totalBudget − expenseSoFar) / daysLeftInclToday), or (income − expense)/daysLeft without budgets. Tx dated <= iso. */
  function safeToSpendToday(state, iso) {
    var r = monthRange(iso), c = cur(state);
    var daysLeft = daysBetween(iso, r.to) + 1;
    var income = 0, expense = 0, budget = 0;
    state.tx.forEach(function (t) {
      if (t.date < r.from || t.date > iso || t.type === 'transfer') return;
      if (t.type === 'income') income += toMinor(t.amount, c); else expense += toMinor(t.amount, c);
    });
    state.categories.forEach(function (cat) { if (cat.type === 'expense' && !cat.archived) budget += toMinor(cat.budget || 0, c); });
    var pool = budget > 0 ? budget - expense : income - expense;
    return pool <= 0 ? 0 : fromMinor(Math.floor(pool / daysLeft), c);
  }

  /** quickPicks(state, n = 6, todayIso?) → top n {type, catId, amount} in the last 60 days (incl. today); ties → most recent. */
  function quickPicks(state, n, todayIso) {
    n = n == null ? 6 : n;
    var today = todayIso || todayISO(), from = addDays(today, -59), map = {}, list = [];
    state.tx.forEach(function (t) {
      if (t.type === 'transfer' || t.date < from || t.date > today || !getCategory(state, t.catId)) return;
      var key = t.type + '|' + t.catId + '|' + t.amount;
      var e = map[key];
      if (!e) { e = map[key] = { type: t.type, catId: t.catId, amount: t.amount, count: 0, last: '' }; list.push(e); }
      e.count++;
      var stamp = t.date + '|' + (t.created || '');
      if (stamp > e.last) e.last = stamp;
    });
    list.sort(function (a, b) { return b.count - a.count || (a.last < b.last ? 1 : a.last > b.last ? -1 : 0); });
    return list.slice(0, n).map(function (e) { return { type: e.type, catId: e.catId, amount: e.amount }; });
  }

  // ================================================================ recurring
  /** Monthly occurrences keep the anchor day and clamp to month end (31 → Feb 28/29 → Mar 31). */
  function occurrenceInMonth(y, m, day) { return fmt(y, m, Math.min(day, daysInMonth(y, m))); }
  function firstOccurrence(freq, day, fromIso) {
    var p = req(fromIso);
    if (freq === 'weekly') return addDays(fromIso, (day - dayOfWeek(fromIso) + 7) % 7);
    var cand = occurrenceInMonth(p.y, p.m, day);
    if (cand >= fromIso) return cand;
    var n = req(addMonths(fmt(p.y, p.m, 1), 1));
    return occurrenceInMonth(n.y, n.m, day);
  }
  function nextOccurrence(r, iso) {
    if (r.freq === 'weekly') return addDays(iso, 7);
    var n = req(addMonths(iso.slice(0, 8) + '01', 1));
    return occurrenceInMonth(n.y, n.m, r.day);
  }
  function checkRecurringShape(freq, day) {
    if (freq !== 'monthly' && freq !== 'weekly') fail('err_recurring');
    if (typeof day !== 'number' || day % 1 !== 0) fail('err_recurring');
    if (freq === 'monthly' && (day < 1 || day > 31)) fail('err_recurring');
    if (freq === 'weekly' && (day < 0 || day > 6)) fail('err_recurring');
  }
  function checkCount(n) {
    if (n === null || n === undefined) return null;
    if (typeof n !== 'number' || n % 1 !== 0 || n < 0) fail('err_recurring');
    return n;
  }
  function activeRecurring(state) { return state.recurring.filter(function (r) { return r.active; }); }
  /**
   * addRecurring(state, {type, amount, catId, note?, freq, day?, startDate?, walletId?, memberId?,
   *                      kind?: 'tx'|'goal', goalId?, remainingCount?, loanId?}, todayIso?)
   * day defaults to startDate's day (monthly, 1–31, clamped per month) or weekday (weekly, 0–6).
   * nextDate = first occurrence ≥ startDate (default today).
   */
  function addRecurring(state, input, todayIso) {
    input = input || {};
    var kind = input.kind === 'goal' ? 'goal' : 'tx';
    var start = input.startDate || todayIso || todayISO();
    req(start);
    var day = input.day === undefined || input.day === null || input.day === ''
      ? (input.freq === 'weekly' ? dayOfWeek(start) : req(start).d) : Number(input.day);
    checkRecurringShape(input.freq, day);
    var r = { id: input.id || uid(), kind: kind, amount: money(state, input.amount), note: cleanText(input.note),
      freq: input.freq, day: day, walletId: walletOrDefault(state, input.walletId),
      nextDate: firstOccurrence(input.freq, day, start), remainingCount: checkCount(input.remainingCount), active: true };
    if (kind === 'goal') {
      var g = findById(state.goals, input.goalId);
      if (!g) fail('err_goal');
      r.type = null; r.catId = null; r.goalId = g.id;
    } else {
      checkTypeCat(state, input.type, input.catId);
      r.type = input.type; r.catId = input.catId;
      r.memberId = memberOrDefault(state, input.memberId);
    }
    if (input.loanId) r.loanId = input.loanId;
    if (r.remainingCount === 0) r.active = false;
    state.recurring.push(r);
    return r;
  }
  /**
   * Patch any of {type, amount, catId, note, freq, day, active, walletId, memberId, remainingCount}.
   * Only future occurrences change (posted tx are untouched). A schedule change or re-activation
   * recomputes nextDate from today.
   */
  function updateRecurring(state, id, patch, todayIso) {
    var r = findById(state.recurring, id);
    if (!r) fail('err_not_found');
    patch = patch || {};
    var next = {
      amount: 'amount' in patch ? money(state, patch.amount) : r.amount,
      note: 'note' in patch ? cleanText(patch.note) : r.note,
      freq: 'freq' in patch ? patch.freq : r.freq,
      day: 'day' in patch ? Number(patch.day) : r.day,
      active: 'active' in patch ? !!patch.active : r.active,
      walletId: 'walletId' in patch ? walletOrDefault(state, patch.walletId) : r.walletId,
      remainingCount: 'remainingCount' in patch ? checkCount(patch.remainingCount) : r.remainingCount
    };
    if (r.kind !== 'goal') {
      next.type = 'type' in patch ? patch.type : r.type;
      next.catId = 'catId' in patch ? patch.catId : r.catId;
      next.memberId = 'memberId' in patch ? memberOrDefault(state, patch.memberId) : r.memberId;
      checkTypeCat(state, next.type, next.catId);
    }
    checkRecurringShape(next.freq, next.day);
    var reschedule = next.freq !== r.freq || next.day !== r.day || (next.active && !r.active);
    Object.assign(r, next);
    if (r.remainingCount === 0) r.active = false;
    if (reschedule) r.nextDate = firstOccurrence(r.freq, r.day, todayIso || todayISO());
    return r;
  }
  /** Removes the rule; already-posted transactions are kept. */
  function deleteRecurring(state, id) {
    var i = indexById(state.recurring, id);
    if (i < 0) return false;
    state.recurring.splice(i, 1);
    return true;
  }
  /**
   * Posts every missed occurrence with nextDate ≤ today (catch-up), ids `rec_<recurringId>_<date>`,
   * so running it twice never duplicates. remainingCount is decremented per occurrence and the rule
   * deactivates at 0. kind 'goal' posts goalTx (deposits) instead of tx. Returns the posted records.
   */
  function postDueRecurring(state, todayIso) {
    var today = todayIso || todayISO();
    req(today);
    var posted = [];
    state.recurring.forEach(function (r) {
      if (!r.active || !isISODate(r.nextDate)) return;
      var guard = 0;
      while (r.active && r.nextDate <= today && guard++ < 2000) {
        if (r.remainingCount !== null && r.remainingCount !== undefined && r.remainingCount <= 0) { r.active = false; break; }
        var id = 'rec_' + r.id + '_' + r.nextDate;
        try {
          if (r.kind === 'goal') {
            var g = findById(state.goals, r.goalId);
            if (g && !g.archived && !findById(state.goalTx, id)) {
              var gt = { id: id, goalId: g.id, amount: r.amount, date: r.nextDate, note: r.note, walletId: r.walletId,
                recurringId: r.id, created: nowStamp() };
              state.goalTx.push(gt); posted.push(gt);
            }
          } else {
            var tx = addTx(state, { id: id, type: r.type, amount: r.amount, catId: r.catId, note: r.note, date: r.nextDate,
              walletId: r.walletId, memberId: r.memberId, recurringId: r.id });
            if (tx) posted.push(tx);
          }
        } catch (e) {
          if (!(e instanceof DomainError)) throw e; // broken rule (e.g. wallet gone): skip this occurrence
        }
        if (typeof r.remainingCount === 'number') { r.remainingCount--; if (r.remainingCount <= 0) r.active = false; }
        r.nextDate = nextOccurrence(r, r.nextDate);
      }
    });
    return posted;
  }

  // ================================================================ goals
  function activeGoals(state) { return state.goals.filter(function (g) { return !g.archived; }); }
  function goalRecurring(state, goalId) {
    for (var i = 0; i < state.recurring.length; i++) if (state.recurring[i].kind === 'goal' && state.recurring[i].goalId === goalId) return state.recurring[i];
    return null;
  }
  /**
   * addGoal(state, {name, icon?, target, deadline?, walletId?, autoMonthly?, autoDay?}, todayIso?)
   * autoMonthly > 0 also creates a goal-recurring (monthly deposit from walletId, first one on today
   * or the next autoDay).
   */
  function addGoal(state, input, todayIso) {
    input = input || {};
    var name = cleanText(input.name);
    if (!name) fail('err_goal');
    var target;
    try { target = money(state, input.target); } catch (e) { fail('err_goal'); }
    if (input.deadline && !isISODate(input.deadline)) fail('err_goal');
    var auto = 0;
    if (input.autoMonthly != null && input.autoMonthly !== '' && input.autoMonthly !== 0) {
      auto = money(state, input.autoMonthly);
    }
    var walletId = input.walletId ? walletOrDefault(state, input.walletId) : undefined;
    var g = { id: uid(), name: name, icon: input.icon || '🎯', target: target, created: nowStamp(), archived: false };
    if (input.deadline) g.deadline = input.deadline;
    if (walletId) g.walletId = walletId;
    if (auto) g.autoMonthly = auto;
    state.goals.push(g);
    if (auto) {
      addRecurring(state, { kind: 'goal', goalId: g.id, amount: auto, freq: 'monthly', day: input.autoDay,
        walletId: walletId, startDate: todayIso || todayISO(), note: name }, todayIso);
    }
    return g;
  }
  function updateGoal(state, goalId, patch, todayIso) {
    var g = findById(state.goals, goalId);
    if (!g) fail('err_goal');
    patch = patch || {};
    var next = clone(g);
    if ('name' in patch) { next.name = cleanText(patch.name); if (!next.name) fail('err_goal'); }
    if ('icon' in patch) next.icon = patch.icon || '🎯';
    if ('target' in patch) { try { next.target = money(state, patch.target); } catch (e) { fail('err_goal'); } }
    if ('deadline' in patch) {
      if (patch.deadline && !isISODate(patch.deadline)) fail('err_goal');
      if (patch.deadline) next.deadline = patch.deadline; else delete next.deadline;
    }
    if ('walletId' in patch) { if (patch.walletId) next.walletId = walletOrDefault(state, patch.walletId); else delete next.walletId; }
    if ('archived' in patch) {
      next.archived = !!patch.archived;
    }
    var rec = goalRecurring(state, goalId);
    if ('autoMonthly' in patch) {
      var auto = patch.autoMonthly ? money(state, patch.autoMonthly) : 0;
      if (auto) next.autoMonthly = auto; else delete next.autoMonthly;
    }
    Object.keys(g).forEach(function (k) { delete g[k]; });
    Object.assign(g, next);
    if ('autoMonthly' in patch) {
      if (!g.autoMonthly && rec) deleteRecurring(state, rec.id);
      else if (g.autoMonthly && rec) { rec.amount = g.autoMonthly; if (g.walletId) rec.walletId = g.walletId; }
      else if (g.autoMonthly) addRecurring(state, { kind: 'goal', goalId: g.id, amount: g.autoMonthly, freq: 'monthly',
        walletId: g.walletId, startDate: todayIso || todayISO(), note: g.name }, todayIso);
    }
    return g;
  }
  /** Deletes the goal, its contributions and its auto-saving rule. */
  function deleteGoal(state, goalId) {
    var i = indexById(state.goals, goalId);
    if (i < 0) return false;
    state.goals.splice(i, 1);
    state.goalTx = state.goalTx.filter(function (t) { return t.goalId !== goalId; });
    state.recurring = state.recurring.filter(function (r) { return !(r.kind === 'goal' && r.goalId === goalId); });
    return true;
  }
  function goalSaved(state, goalId) {
    var c = cur(state), m = 0;
    state.goalTx.forEach(function (t) { if (t.goalId === goalId) m += toMinor(t.amount, c); });
    return fromMinor(m, c);
  }
  /**
   * contribute(state, goalId, amount, date?, walletId?, note?): amount > 0 deposits (money leaves walletId),
   * < 0 withdraws (money returns to walletId); a withdraw cannot take the goal below 0.
   */
  function contribute(state, goalId, amount, date, walletId, note) {
    var g = findById(state.goals, goalId);
    if (!g) fail('err_goal');
    var c = cur(state);
    var a = parseSigned(amount, c);
    if (a === 0) fail('err_amount');
    var d = date || todayISO(); req(d);
    var w = walletId || g.walletId;
    if (w && !getWallet(state, w)) fail('err_wallet');
    if (a < 0 && toMinor(goalSaved(state, goalId), c) + toMinor(a, c) < 0) fail('err_withdraw_exceeds');
    var t = { id: uid(), goalId: goalId, amount: a, date: d, note: cleanText(note) };
    if (w) t.walletId = w;
    state.goalTx.push(t);
    return t;
  }
  /** Whole months until the deadline; a started partial month counts as one; 0 if past. */
  function monthsUntil(fromIso, toIso) {
    var a = req(fromIso), b = req(toIso);
    if (toIso <= fromIso) return 0;
    return (b.y - a.y) * 12 + (b.m - a.m) + (b.d > a.d ? 1 : 0);
  }
  /**
   * {saved, target, pct, remaining, monthsLeft, monthlyNeeded, status, expectedByNow, milestone}
   * status: done | no_deadline | behind (saved < target × (elapsed/total − 5%)) | on_track.
   * Elapsed time runs from the goal's created date (local) to the deadline.
   */
  function goalProgress(state, goalId, todayIso) {
    var g = findById(state.goals, goalId);
    if (!g) fail('err_goal');
    var c = cur(state), today = todayIso || todayISO();
    var savedM = toMinor(goalSaved(state, goalId), c), targetM = toMinor(g.target, c);
    var saved = fromMinor(savedM, c), remaining = fromMinor(Math.max(0, targetM - savedM), c);
    var ratio = targetM > 0 ? savedM / targetM : 0;
    var pct = Math.min(100, Math.round(ratio * 1000) / 10);
    var milestone = ratio >= 1 ? 100 : ratio >= 0.75 ? 75 : ratio >= 0.5 ? 50 : ratio >= 0.25 ? 25 : 0;
    var monthsLeft = null, monthlyNeeded = null, expectedByNow = null, status;
    if (g.deadline) {
      monthsLeft = monthsUntil(today, g.deadline);
      monthlyNeeded = fromMinor(Math.ceil((targetM - Math.min(savedM, targetM)) / Math.max(1, monthsLeft)), c);
      var start = g.created ? todayISO(g.created) : today;
      var total = daysBetween(start, g.deadline), elapsed = daysBetween(start, today);
      var frac = total <= 0 ? 1 : Math.max(0, Math.min(1, elapsed / total));
      expectedByNow = fromMinor(Math.round(targetM * frac), c);
      status = ratio >= 1 ? 'done' : (savedM < targetM * (frac - 0.05) ? 'behind' : 'on_track');
    } else status = ratio >= 1 ? 'done' : 'no_deadline';
    return { saved: saved, target: g.target, pct: pct, remaining: remaining, monthsLeft: monthsLeft,
      monthlyNeeded: monthlyNeeded, status: status, expectedByNow: expectedByNow, milestone: milestone };
  }

  // ================================================================ debts
  function openDebts(state) { return state.debts.filter(function (d) { return !d.closed; }); }
  /** addDebt(state, {person, phone?, direction: 'lent'|'borrowed', amount, date?, dueDate?, note?, walletId?}). lent = they owe me. */
  function addDebt(state, input) {
    input = input || {};
    var person = cleanText(input.person);
    if (!person || (input.direction !== 'lent' && input.direction !== 'borrowed')) fail('err_debt');
    var amount = money(state, input.amount);
    var date = input.date || todayISO(); req(date);
    if (input.dueDate) req(input.dueDate);
    var d = { id: uid(), person: person, phone: cleanText(input.phone), direction: input.direction, amount: amount,
      date: date, note: cleanText(input.note), closed: false };
    if (input.dueDate) d.dueDate = input.dueDate;
    if (input.walletId) d.walletId = walletOrDefault(state, input.walletId);
    state.debts.push(d);
    return d;
  }
  function debtOutstanding(state, debtId) {
    var d = findById(state.debts, debtId);
    if (!d) fail('err_debt');
    var c = cur(state), m = toMinor(d.amount, c);
    state.debtPayments.forEach(function (p) { if (p.debtId === debtId) m -= toMinor(p.amount, c); });
    return fromMinor(Math.max(0, m), c);
  }
  /** Records a (partial) repayment; auto-closes at 0; more than outstanding → err_overpay. */
  function payDebt(state, debtId, amount, date, walletId) {
    var d = findById(state.debts, debtId);
    if (!d) fail('err_debt');
    var c = cur(state), a = money(state, amount);
    var out = toMinor(debtOutstanding(state, debtId), c);
    if (d.closed || toMinor(a, c) > out) fail('err_overpay');
    var dt = date || todayISO(); req(dt);
    var p = { id: uid(), debtId: debtId, amount: a, date: dt };
    var w = walletId || d.walletId;
    if (w) p.walletId = walletOrDefault(state, w);
    state.debtPayments.push(p);
    if (toMinor(a, c) === out) d.closed = true;
    return p;
  }
  function deleteDebt(state, debtId) {
    var i = indexById(state.debts, debtId);
    if (i < 0) return false;
    state.debts.splice(i, 1);
    state.debtPayments = state.debtPayments.filter(function (p) { return p.debtId !== debtId; });
    return true;
  }
  /** {owedToMe, iOwe, overdue: [{debtId, person, direction, outstanding, dueDate, daysOverdue}]} (open debts only). */
  function debtsSummary(state, todayIso) {
    var c = cur(state), today = todayIso || todayISO(), owed = 0, owe = 0, overdue = [];
    openDebts(state).forEach(function (d) {
      var out = debtOutstanding(state, d.id);
      if (d.direction === 'lent') owed += toMinor(out, c); else owe += toMinor(out, c);
      if (d.dueDate && d.dueDate < today && out > 0) overdue.push({ debtId: d.id, person: d.person, direction: d.direction,
        outstanding: out, dueDate: d.dueDate, daysOverdue: daysBetween(d.dueDate, today) });
    });
    overdue.sort(function (a, b) { return b.daysOverdue - a.daysOverdue; });
    return { owedToMe: fromMinor(owed, c), iOwe: fromMinor(owe, c), overdue: overdue };
  }
  var CUR_AR = { JOD: 'دينار', USD: 'دولار', EGP: 'جنيه', SAR: 'ريال', AED: 'درهم', KWD: 'دينار كويتي', BHD: 'دينار بحريني', OMR: 'ريال عماني' };
  /** wa.me digits: strips non-digits and a leading 00; Jordanian local 07XXXXXXXX → 9627XXXXXXXX. */
  function waDigits(phone) {
    var p = String(phone || '').replace(/[^\d٠-٩۰-۹]/g, '');
    p = normalizeDigits(p).replace(/^00/, '');
    if (/^07\d{8}$/.test(p)) p = '962' + p.slice(1);
    return p;
  }
  /** https://wa.me/<digits|empty>?text=<polite AR/EN message with outstanding amount and due date>. */
  function whatsAppReminder(state, debtId, lang) {
    var d = findById(state.debts, debtId);
    if (!d) fail('err_debt');
    var c = cur(state), l = lang || state.settings.lang || 'ar';
    var amt = debtOutstanding(state, debtId).toFixed(decimals(c));
    var text;
    if (l === 'ar') {
      var money_ar = amt + ' ' + (CUR_AR[c] || c);
      text = d.direction === 'lent'
        ? 'مرحباً ' + d.person + '، تذكير لطيف بخصوص مبلغ ' + money_ar + (d.dueDate ? ' وكان موعد سداده ' + d.dueDate : '') + '. شكراً لك 🌷'
        : 'مرحباً ' + d.person + '، حابب أطمنك إني ما نسيت مبلغ ' + money_ar + ' اللي عليّ' + (d.dueDate ? '، وإن شاء الله بسدده قبل ' + d.dueDate : '') + '. شكراً لك 🌷';
    } else {
      var money_en = amt + ' ' + c;
      text = d.direction === 'lent'
        ? 'Hi ' + d.person + ', a friendly reminder about the ' + money_en + (d.dueDate ? ' that was due on ' + d.dueDate : '') + '. Thank you!'
        : 'Hi ' + d.person + ", just letting you know I haven't forgotten the " + money_en + ' I owe you' + (d.dueDate ? '; I will settle it by ' + d.dueDate : '') + '. Thank you!';
    }
    return 'https://wa.me/' + waDigits(d.phone) + '?text=' + encodeURIComponent(text);
  }

  // ================================================================ assets & gold
  function checkAsset(state, a) {
    if (!ASSET_KINDS[a.kind] || !a.name) fail('err_asset');
    if (a.kind === 'gold') {
      if (!(typeof a.grams === 'number' && a.grams > 0 && a.grams < 1e6) || !KARATS[a.karat]) fail('err_asset');
    } else if (!(typeof a.value === 'number' && a.value >= 0)) fail('err_asset');
  }
  function assetFields(state, input, base) {
    var a = Object.assign({}, base || {});
    var c = cur(state);
    if ('kind' in input) a.kind = input.kind;
    if ('name' in input) a.name = cleanText(input.name);
    if ('grams' in input) { try { a.grams = Math.round(parseAmount(input.grams, 'JOD') * 1000) / 1000; } catch (e) { fail('err_asset'); } }
    if ('karat' in input) a.karat = Number(input.karat);
    if ('value' in input) { try { a.value = parseAmount(input.value, c); } catch (e) { fail('err_asset'); } }
    if ('purchaseValue' in input && input.purchaseValue != null && input.purchaseValue !== '') {
      try { a.purchaseValue = parseAmount(input.purchaseValue, c); } catch (e) { fail('err_asset'); }
    }
    if ('date' in input) { if (input.date) req(input.date); a.date = input.date || todayISO(); }
    if ('note' in input) a.note = cleanText(input.note);
    if (a.kind === 'gold') delete a.value; else { delete a.grams; delete a.karat; }
    return a;
  }
  /** addAsset(state, {kind, name, grams?, karat?, value?, purchaseValue?, date?, note?}). Available to everyone. */
  function addAsset(state, input) {
    input = input || {};
    var a = assetFields(state, Object.assign({ date: '', note: '' }, input), { id: uid() });
    checkAsset(state, a);
    state.assets.push(a);
    return a;
  }
  function updateAsset(state, id, patch) {
    var a = findById(state.assets, id);
    if (!a) fail('err_not_found');
    var next = assetFields(state, patch || {}, a);
    checkAsset(state, next);
    Object.keys(a).forEach(function (k) { delete a[k]; });
    Object.assign(a, next);
    return a;
  }
  function deleteAsset(state, id) {
    var i = indexById(state.assets, id);
    if (i < 0) return false;
    state.assets.splice(i, 1);
    return true;
  }
  /** gold: grams × settings.goldPrices[karat]; others: value. Accepts the asset or its id. */
  function assetValue(state, asset) {
    var a = typeof asset === 'string' ? findById(state.assets, asset) : asset;
    if (!a) fail('err_not_found');
    var c = cur(state);
    if (a.kind === 'gold') {
      var price = Number((state.settings.goldPrices || {})[a.karat]) || 0;
      return fromMinor(Math.round(Number(a.grams) * toMinor(price, c)), c);
    }
    return round(a.value || 0, c);
  }
  /** setGoldPrices(state, {24, 21, 18}, date?): per-gram prices in the app currency (partial update ok). */
  function setGoldPrices(state, prices, date) {
    prices = prices || {};
    var next = Object.assign({ 24: 0, 21: 0, 18: 0 }, state.settings.goldPrices || {});
    Object.keys(KARATS).forEach(function (k) { if (prices[k] != null && prices[k] !== '') next[k] = parseAmount(prices[k], cur(state)); });
    var d = date || todayISO(); req(d);
    state.settings.goldPrices = next;
    state.settings.goldPricesUpdated = d;
    return next;
  }

  // ================================================================ installment loans
  /**
   * addInstallmentLoan(state, {name, lender?, monthlyPayment, totalMonths, startDate, walletId?, paidInstallments?}, todayIso?)
   * Creates the loan + a monthly recurring (category cat_loan, anchor day = startDate's day,
   * remainingCount). Installments dated before today are assumed already paid outside Wafra unless
   * paidInstallments is given explicitly.
   */
  function addInstallmentLoan(state, input, todayIso) {
    input = input || {};
    var name = cleanText(input.name);
    var total = Number(input.totalMonths);
    if (!name || !(total % 1 === 0 && total >= 1 && total <= 600) || !isISODate(input.startDate)) fail('err_loan');
    var pay;
    try { pay = money(state, input.monthlyPayment); } catch (e) { fail('err_loan'); }
    var walletId = walletOrDefault(state, input.walletId);
    if (!getCategory(state, 'cat_loan')) state.categories.push(defaultCategories().filter(function (c) { return c.id === 'cat_loan'; })[0]);
    var today = todayIso || todayISO();
    var paid = input.paidInstallments;
    var anchor = req(input.startDate).d;
    var first = input.startDate;
    if (paid == null) {
      paid = 0;
      while (paid < total && first < today) { paid++; first = nextOccurrence({ freq: 'monthly', day: anchor }, first); }
    } else {
      paid = Number(paid);
      if (!(paid % 1 === 0 && paid >= 0 && paid <= total)) fail('err_loan');
      for (var i = 0; i < paid; i++) first = nextOccurrence({ freq: 'monthly', day: anchor }, first);
    }
    var loanId = uid();
    var r = addRecurring(state, { type: 'expense', catId: 'cat_loan', amount: pay, freq: 'monthly', day: anchor,
      startDate: first, walletId: walletId, note: name, remainingCount: total - paid, loanId: loanId }, today);
    var loan = { id: loanId, name: name, lender: cleanText(input.lender), monthlyPayment: pay, totalMonths: total,
      startDate: input.startDate, walletId: walletId, catId: 'cat_loan', recurringId: r.id };
    state.loans.push(loan);
    return loan;
  }
  /** monthlyPayment × installments not yet posted. */
  function loanRemaining(state, loanId) {
    var l = findById(state.loans, loanId);
    if (!l) fail('err_not_found');
    var c = cur(state), r = findById(state.recurring, l.recurringId), left;
    if (r) left = typeof r.remainingCount === 'number' ? r.remainingCount : 0;
    else left = Math.max(0, l.totalMonths - state.tx.filter(function (t) { return t.recurringId === l.recurringId; }).length);
    return fromMinor(toMinor(l.monthlyPayment, c) * left, c);
  }
  /** Removes the loan and its recurring rule (posted installments stay). */
  function deleteLoan(state, loanId) {
    var i = indexById(state.loans, loanId);
    if (i < 0) return false;
    deleteRecurring(state, state.loans[i].recurringId);
    state.loans.splice(i, 1);
    return true;
  }

  // ================================================================ net worth & briefing
  /** {wallets, assets, goals, receivables, payables, loans, total}; wallet balances as of iso. */
  function netWorth(state, iso) {
    var c = cur(state), m = { wallets: 0, assets: 0, goals: 0, receivables: 0, payables: 0, loans: 0 };
    state.wallets.forEach(function (w) { m.wallets += toMinor(walletBalance(state, w.id, iso), c); });
    state.assets.forEach(function (a) { m.assets += toMinor(assetValue(state, a), c); });
    state.goals.forEach(function (g) { m.goals += toMinor(goalSaved(state, g.id), c); });
    openDebts(state).forEach(function (d) {
      var o = toMinor(debtOutstanding(state, d.id), c);
      if (d.direction === 'lent') m.receivables += o; else m.payables += o;
    });
    state.loans.forEach(function (l) { m.loans += toMinor(loanRemaining(state, l.id), c); });
    var out = {};
    Object.keys(m).forEach(function (k) { out[k] = fromMinor(m[k], c); });
    out.total = fromMinor(m.wallets + m.assets + m.goals + m.receivables - m.payables - m.loans, c);
    return out;
  }

  var SEV = { high: 0, med: 1, low: 2 };
  /**
   * Up to 5 items {kind, severity, titleKey, params, date}, sorted by severity then date.
   * The 'safe' item is always included (it is the headline). Kinds and params:
   *   safe   brief_safe {amount, currency}
   *   bill   brief_bill_today|_tomorrow|_soon {name, catName, amount, currency, date, days, recurringId}
   *          (active recurring expenses incl. loan installments with nextDate ≤ iso+7)
   *   debt   brief_debt_{lent|borrowed}_{overdue|due} {person, amount, currency, date, days, debtId}
   *          (open debts due within 3 days or overdue; days = days until due, negative when overdue)
   *   budget brief_budget_over (>100%) | brief_budget_near (≥80%; daily categories only) {catId, name, pct, spent, budget, currency}
   *   goal   brief_goal_behind {goalId, name, saved, expectedByNow, currency}
   *   posted brief_posted {count, names} recurring items posted today
   */
  function todayBriefing(state, iso, lang) {
    var today = iso || todayISO(), c = cur(state), l = lang || state.settings.lang || 'ar';
    var items = [];
    state.recurring.forEach(function (r) {
      if (!r.active || r.kind === 'goal' || r.type !== 'expense' || !isISODate(r.nextDate)) return;
      var days = daysBetween(today, r.nextDate);
      if (days > 7) return;
      days = Math.max(0, days);
      var catName = categoryName(state, r.catId, l);
      items.push({ kind: 'bill', severity: days <= 1 ? 'high' : days <= 3 ? 'med' : 'low',
        titleKey: days === 0 ? 'brief_bill_today' : days === 1 ? 'brief_bill_tomorrow' : 'brief_bill_soon',
        params: { name: r.note || catName, catName: catName, amount: r.amount, currency: c, date: r.nextDate, days: days, recurringId: r.id },
        date: r.nextDate });
    });
    openDebts(state).forEach(function (d) {
      if (!d.dueDate) return;
      var days = daysBetween(today, d.dueDate);
      if (days > 3) return;
      var over = days < 0;
      items.push({ kind: 'debt', severity: days <= 0 ? 'high' : 'med',
        titleKey: 'brief_debt_' + d.direction + (over ? '_overdue' : '_due'),
        params: { person: d.person, amount: debtOutstanding(state, d.id), currency: c, date: d.dueDate, days: days, debtId: d.id },
        date: d.dueDate });
    });
    monthSummary(state, today).byCategory.forEach(function (b) {
      if (b.pct === null || b.pct < 80) return;
      var bc = getCategory(state, b.catId);
      if (bc && bc.kind === 'monthly' && b.pct <= 100) return; // fixed bills (rent, installments) hit 100% by design
      items.push({ kind: 'budget', severity: b.pct > 100 ? 'high' : 'med', titleKey: b.pct > 100 ? 'brief_budget_over' : 'brief_budget_near',
        params: { catId: b.catId, name: categoryName(state, b.catId, l), pct: b.pct, spent: b.spent, budget: b.budget, currency: c }, date: today });
    });
    activeGoals(state).forEach(function (g) {
      var p = goalProgress(state, g.id, today);
      if (p.status === 'behind') items.push({ kind: 'goal', severity: 'med', titleKey: 'brief_goal_behind',
        params: { goalId: g.id, name: g.name, saved: p.saved, expectedByNow: p.expectedByNow, currency: c }, date: g.deadline || today });
    });
    var postedNames = [];
    var postedToday = function (x) { return x.recurringId && (x.date === today || (x.created && todayISO(x.created) === today)); };
    state.tx.forEach(function (t) { if (postedToday(t)) postedNames.push(t.note || categoryName(state, t.catId, l)); });
    state.goalTx.forEach(function (t) { if (postedToday(t)) { var g = findById(state.goals, t.goalId); postedNames.push(g ? g.name : t.note); } });
    if (postedNames.length) items.push({ kind: 'posted', severity: 'low', titleKey: 'brief_posted',
      params: { count: postedNames.length, names: postedNames.slice(0, 3) }, date: today });
    var sort = function (a, b) { return SEV[a.severity] - SEV[b.severity] || (a.date < b.date ? -1 : a.date > b.date ? 1 : 0); };
    items.sort(sort);
    var safe = safeToSpendToday(state, today);
    var out = items.slice(0, 4);
    out.push({ kind: 'safe', severity: safe > 0 ? 'low' : 'med', titleKey: 'brief_safe', params: { amount: safe, currency: c }, date: today });
    return out.sort(sort);
  }

  // ================================================================ hashing
  /** FNV-1a 32-bit over UTF-16 code units → unsigned int (deterministic demo seed). */
  function fnv1a(str) {
    var h = 0x811c9dc5;
    for (var i = 0; i < str.length; i++) { h ^= str.charCodeAt(i); h = Math.imul(h, 0x01000193) >>> 0; }
    return h >>> 0;
  }

  // ================================================================ backup / household merge
  function exportJSON(state) {
    return JSON.stringify({ app: 'wafra', version: STATE_VERSION, exported: nowStamp(), state: state }, null, 2);
  }
  function isStr(x) { return typeof x === 'string'; }
  function isNum(x) { return typeof x === 'number' && isFinite(x); }
  function optStr(x) { return x == null || typeof x === 'string'; }
  function optDate(x) { return x == null || x === '' || isISODate(x); }
  var VALIDATORS = {
    categories: function (x) { return TX_TYPES[x.type] && (isStr(x.name) || (x.name && typeof x.name === 'object' && optStr(x.name.en) && optStr(x.name.ar)))
      && isNum(x.budget) && x.budget >= 0 && (x.kind === 'daily' || x.kind === 'monthly') && optStr(x.icon); },
    wallets: function (x) { return isStr(x.name) && WALLET_KINDS[x.kind] && isNum(x.openingBalance) && optStr(x.icon); },
    tx: function (x) {
      if (!(isNum(x.amount) && x.amount > 0 && x.amount <= MAX_AMOUNT && isISODate(x.date) && isStr(x.walletId) && optStr(x.note) && optStr(x.memberId))) return false;
      return x.type === 'transfer' ? isStr(x.toWalletId) : (TX_TYPES[x.type] && isStr(x.catId));
    },
    recurring: function (x) {
      if (!(isNum(x.amount) && x.amount > 0 && (x.freq === 'monthly' || x.freq === 'weekly') && isNum(x.day) && isISODate(x.nextDate)
        && (x.remainingCount === null || (isNum(x.remainingCount) && x.remainingCount >= 0)) && isStr(x.walletId) && optStr(x.note))) return false;
      if (x.freq === 'monthly' ? (x.day < 1 || x.day > 31) : (x.day < 0 || x.day > 6)) return false;
      return x.kind === 'goal' ? isStr(x.goalId) : (x.kind === 'tx' && TX_TYPES[x.type] && isStr(x.catId));
    },
    goals: function (x) { return isStr(x.name) && isNum(x.target) && x.target > 0 && optDate(x.deadline) && optStr(x.walletId)
      && (x.autoMonthly == null || isNum(x.autoMonthly)); },
    goalTx: function (x) { return isStr(x.goalId) && isNum(x.amount) && isISODate(x.date) && optStr(x.walletId) && optStr(x.note); },
    debts: function (x) { return isStr(x.person) && (x.direction === 'lent' || x.direction === 'borrowed') && isNum(x.amount) && x.amount > 0
      && isISODate(x.date) && optDate(x.dueDate) && optStr(x.phone) && optStr(x.walletId) && optStr(x.note); },
    debtPayments: function (x) { return isStr(x.debtId) && isNum(x.amount) && x.amount > 0 && isISODate(x.date) && optStr(x.walletId); },
    loans: function (x) { return isStr(x.name) && isNum(x.monthlyPayment) && x.monthlyPayment > 0 && isNum(x.totalMonths) && x.totalMonths >= 1
      && isISODate(x.startDate) && isStr(x.recurringId); },
    assets: function (x) { return ASSET_KINDS[x.kind] && isStr(x.name) && optDate(x.date) && optStr(x.note)
      && (x.kind === 'gold' ? (isNum(x.grams) && x.grams > 0 && KARATS[x.karat]) : (isNum(x.value) && x.value >= 0)); }
  };
  /** Parses + fully validates a backup; returns the migrated incoming state or throws err_backup. Never touches `state`. */
  function readPayload(state, json) {
    var data = json;
    if (typeof json === 'string') { try { data = JSON.parse(json.replace(/^﻿/, '')); } catch (e) { fail('err_backup', 'json'); } }
    if (!data || typeof data !== 'object' || data.app !== 'wafra' || !isNum(data.version) || data.version < 1 || data.version > ENVELOPE_VERSION
      || !data.state || typeof data.state !== 'object' || Array.isArray(data.state)) fail('err_backup', 'envelope');
    var src = clone(data.state);
    if (src.settings != null && (typeof src.settings !== 'object' || Array.isArray(src.settings))) fail('err_backup', 'settings');
    COLLECTIONS.forEach(function (k) { if (src[k] != null && !Array.isArray(src[k])) fail('err_backup', k); });
    var s = src.settings || {};
    if (s.members != null && !Array.isArray(s.members)) fail('err_backup', 'members');
    // W59: native (.NET) exports carry tombstones ({deleted: true}) in every collection and in settings.members. They are
    // never imported as live records; their ids are applied as deletions after the merge (applyTombstones).
    var tombs = { members: [] };
    var splitTombs = function (list, key) {
      return list.filter(function (item, i) {
        if (!item || typeof item !== 'object' || item.deleted !== true) return true;
        if (!isStr(item.id) || !item.id) fail('err_backup', key + '[' + i + ']');
        tombs[key].push(item.id);
        return false;
      });
    };
    COLLECTIONS.forEach(function (k) { tombs[k] = []; if (Array.isArray(src[k])) src[k] = splitTombs(src[k], k); });
    if (Array.isArray(s.members)) s.members = splitTombs(s.members, 'members');
    (s.members || []).forEach(function (m, i) { if (!m || !isStr(m.id) || !m.id || !isStr(m.name)) fail('err_backup', 'members[' + i + ']'); });
    if (s.currency != null && !isStr(s.currency)) fail('err_backup', 'currency');
    // fill v1 → v2 fields without injecting default records, then validate every record
    var hadMembers = Array.isArray(s.members) && s.members.length > 0;
    migrateInto(src, false);
    if (!hadMembers) src.settings.members = [];
    var seen = {};
    COLLECTIONS.forEach(function (k) {
      seen[k] = {};
      src[k].forEach(function (item, i) {
        if (!item || typeof item !== 'object' || !isStr(item.id) || !item.id || !VALIDATORS[k](item)) fail('err_backup', k + '[' + i + ']');
        seen[k][item.id] = 1;
      });
    });
    // a record cannot be both live and deleted in one file
    COLLECTIONS.forEach(function (k) { tombs[k].forEach(function (id) { if (seen[k][id]) fail('err_backup', k + ' ' + id + ' live and deleted'); }); });
    tombs.members.forEach(function (id) { if (findById(src.settings.members, id)) fail('err_backup', 'members ' + id + ' live and deleted'); });
    // referential integrity against incoming ∪ local
    var has = function (k, id) { return !!seen[k][id] || !!findById(state[k] || [], id); };
    src.tx.forEach(function (t, i) {
      if (!has('wallets', t.walletId) || (t.type === 'transfer' ? !has('wallets', t.toWalletId) : !has('categories', t.catId))) fail('err_backup', 'tx[' + i + ']');
    });
    src.recurring.forEach(function (r, i) { if (r.kind === 'goal' ? !has('goals', r.goalId) : !has('categories', r.catId)) fail('err_backup', 'recurring[' + i + ']'); });
    src.goalTx.forEach(function (t, i) { if (!has('goals', t.goalId)) fail('err_backup', 'goalTx[' + i + ']'); });
    src.debtPayments.forEach(function (p, i) { if (!has('debts', p.debtId)) fail('err_backup', 'debtPayments[' + i + ']'); });
    var srcCur = (s.currency || 'JOD').toUpperCase();
    if (srcCur !== cur(state).toUpperCase() && state.tx.length && src.tx.length) fail('err_currency');
    return { src: src, srcSettings: s, srcCur: srcCur, envelope: data.version, hashSchema: data.hashSchema, tombstones: tombs };
  }
  /** Which live records may point at a record of each collection. A tombstone may not remove a record that is still used. */
  var TOMBSTONE_REFS = {
    wallets: [['tx', 'walletId'], ['tx', 'toWalletId'], ['recurring', 'walletId'], ['goals', 'walletId'], ['goalTx', 'walletId'],
      ['debts', 'walletId'], ['debtPayments', 'walletId'], ['loans', 'walletId']],
    categories: [['tx', 'catId'], ['recurring', 'catId'], ['loans', 'catId']],
    goals: [['goalTx', 'goalId'], ['recurring', 'goalId']],
    debts: [['debtPayments', 'debtId']],
    recurring: [['loans', 'recurringId']],
    loans: [['recurring', 'loanId']]
  };
  /**
   * W59: apply the payload's tombstones to the merged draft: a local record whose id the file marks deleted is removed (this
   * prototype deletes by removal; it has no deleted flag). If a removed record is still referenced by a surviving record
   * (e.g. a deleted wallet that still has transactions here), the whole file is refused: err_tombstone_conflict.
   */
  function applyTombstones(draft, tombs) {
    var removed = 0, gone = {};
    COLLECTIONS.forEach(function (k) {
      gone[k] = {};
      tombs[k].forEach(function (id) {
        var i = indexById(draft[k], id);
        if (i >= 0) { draft[k].splice(i, 1); gone[k][id] = 1; removed++; }
      });
    });
    Object.keys(TOMBSTONE_REFS).forEach(function (k) {
      if (!Object.keys(gone[k]).length) return;
      TOMBSTONE_REFS[k].forEach(function (ref) {
        draft[ref[0]].forEach(function (x) { if (x[ref[1]] && gone[k][x[ref[1]]]) fail('err_tombstone_conflict', ref[0] + '.' + ref[1] + ' -> ' + k); });
      });
    });
    var ls = draft.settings;
    tombs.members.forEach(function (id) {
      var i = indexById(ls.members, id);
      if (i < 0) return;
      var used = id === ls.currentMemberId || ls.members.length === 1
        || draft.tx.some(function (t) { return t.memberId === id; }) || draft.recurring.some(function (r) { return r.memberId === id; });
      if (used) fail('err_tombstone_conflict', 'members -> ' + id);
      ls.members.splice(i, 1); removed++;
    });
    return removed;
  }
  /** Merge into a draft, apply tombstones, and commit only if everything succeeded (the state is untouched on any error). */
  function applyPayload(state, p, opts) {
    var draft = clone(state);
    var res = mergeInto(draft, p, opts);
    res.removed = applyTombstones(draft, p.tombstones);
    Object.keys(state).forEach(function (k) { if (!(k in draft)) delete state[k]; });
    Object.keys(draft).forEach(function (k) { state[k] = draft[k]; });
    return res;
  }
  function mergeInto(state, p, opts) {
    var res = { added: 0, updated: 0 };
    COLLECTIONS.forEach(function (k) {
      p.src[k].forEach(function (item) {
        var i = indexById(state[k], item.id);
        if (i < 0) { state[k].push(item); res.added++; return; }
        // recurring: keep the copy that is further along, so remainingCount/nextDate never rewind
        if (k === 'recurring' && item.nextDate < state[k][i].nextDate) return;
        state[k][i] = item; res.updated++;
      });
    });
    var ls = state.settings, s = p.srcSettings;
    (s.members || []).forEach(function (m) {
      var mine = findById(ls.members, m.id);
      if (mine) mine.name = m.name; else ls.members.push({ id: m.id, name: m.name });
    });
    if (s.goldPrices && isStr(s.goldPricesUpdated) && s.goldPricesUpdated > (ls.goldPricesUpdated || '')) {
      var gp = {};
      Object.keys(KARATS).forEach(function (k) { gp[k] = isNum(Number(s.goldPrices[k])) ? Number(s.goldPrices[k]) : 0; });
      ls.goldPrices = gp; ls.goldPricesUpdated = s.goldPricesUpdated;
    }
    if (CURRENCIES.indexOf(p.srcCur) >= 0 && p.srcCur !== cur(state) && !state.tx.some(function (t) { return !p.src.tx.some(function (x) { return x.id === t.id; }); })) {
      ls.currency = p.srcCur;
    }
    return res;
  }
  /**
   * Restore a backup (JSON string or object; envelope v1–v2 from this prototype, v3 from the .NET app). The WHOLE payload
   * is validated first (shapes, types, references); any problem → err_backup and state is untouched. Then merges by id
   * (incoming copy wins, except recurring rules keep the furthest nextDate). Native tombstones ({deleted: true}) are never
   * imported; they remove the matching local record, or refuse the whole file (err_tombstone_conflict) if that record is
   * still used here. Settings: members merged, newer gold prices adopted, currency adopted when this device has no other
   * data. Returns {added, updated, removed}.
   */
  function importJSON(state, json) { return applyPayload(state, readPayload(state, json), { household: false }); }
  /** Household sync: same validation + merge as importJSON. Idempotent. */
  function mergeHousehold(state, json) {
    var p = readPayload(state, json);
    // W56: .NET exports (envelope 3, hashSchema) break equal-version ties by content hash; this prototype does not, so a
    // household merge with them could silently disagree on money. Restore (importJSON) of such a file is fine.
    if (p.envelope > STATE_VERSION || p.hashSchema != null) fail('err_merge_version');
    return applyPayload(state, p, { household: true });
  }

  // ================================================================ csv
  function csvCell(v) {
    var s = v == null ? '' : String(v);
    if (/^[=+\-@\t\r]/.test(s)) s = "'" + s; // formula-injection guard
    return /[",\r\n]/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s;
  }
  /** date,type,category,amount,note — sorted by date; bounds inclusive; transfers show "From → To". No BOM. */
  function toCSV(state, fromIso, toIso) {
    var d = decimals(cur(state));
    var rows = state.tx.filter(function (t) { return (!fromIso || t.date >= fromIso) && (!toIso || t.date <= toIso); })
      .slice().sort(function (a, b) { return a.date < b.date ? -1 : a.date > b.date ? 1 : 0; });
    var lines = ['date,type,category,amount,note'];
    rows.forEach(function (t) {
      var cat = t.type === 'transfer'
        ? ((getWallet(state, t.walletId) || {}).name || '') + ' → ' + ((getWallet(state, t.toWalletId) || {}).name || '')
        : categoryName(state, t.catId);
      lines.push([t.date, t.type, cat, Number(t.amount).toFixed(d), t.note].map(csvCell).join(','));
    });
    return lines.join('\r\n') + '\r\n';
  }

  // ================================================================ demo
  function mulberry32(seed) {
    return function () {
      seed = (seed + 0x6D2B79F5) >>> 0;
      var t = seed;
      t = Math.imul(t ^ (t >>> 15), t | 1);
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }
  /**
   * Demo: a married couple in Amman (Omar & Sara), from the 1st of the month two months back to todayIso, JOD amounts.
   * Deterministic demo_* ids (loading twice on the same day adds nothing).
   * On a state without transactions it replaces the members with Omar & Sara and renames the
   * default Bank wallet to Arab Bank. Sets gold prices. Returns counts added.
   */
  function loadDemo(state, todayIso) {
    var today = todayIso || todayISO();
    req(today);
    migrate(state);
    var c = cur(state), ar = state.settings.lang !== 'en';
    var L = function (en, a) { return ar ? a : en; };
    var fresh = state.tx.length === 0;
    var before = {};
    COLLECTIONS.forEach(function (k) { before[k] = state[k].length; });
    var from = monthRange(addMonths(today, -2)).from; // 1st of the month two months back
    var s = state.settings;

    // members
    if (fresh) { s.members = []; }
    [['demo_m_omar', L('Omar', 'عمر')], ['demo_m_sara', L('Sara', 'سارة')]].forEach(function (m) {
      if (!findById(s.members, m[0])) s.members.push({ id: m[0], name: m[1] });
    });
    if (fresh || !findById(s.members, s.currentMemberId)) s.currentMemberId = 'demo_m_omar';
    var OMAR = 'demo_m_omar', SARA = 'demo_m_sara';

    // wallets
    var bank = getWallet(state, 'w_bank');
    if (!bank) { bank = { id: 'w_bank', name: '', kind: 'bank', openingBalance: 0, icon: '🏦', archived: false }; state.wallets.push(bank); }
    if (fresh) { bank.name = L('Arab Bank', 'البنك العربي'); bank.archived = false; if (!bank.openingBalance) bank.openingBalance = round(1350, c); }
    var cash = getWallet(state, 'w_cash');
    if (!cash) { cash = { id: 'w_cash', name: L('Cash', 'نقدي'), kind: 'cash', openingBalance: 0, icon: '💵', archived: false }; state.wallets.push(cash); }
    if (fresh && !cash.openingBalance) cash.openingBalance = round(45, c);
    if (!getWallet(state, 'demo_w_cliq')) state.wallets.push({ id: 'demo_w_cliq', name: L('CliQ wallet', 'محفظة كليك'), kind: 'ewallet',
      openingBalance: round(15, c), icon: '📱', archived: false });

    // categories + budgets
    defaultCategories().forEach(function (cat) { if (!getCategory(state, cat.id)) state.categories.push(cat); });
    var budgets = { cat_groceries: 170, cat_fastfood: 35, cat_coffee: 25, cat_transport: 40, cat_bills: 60, cat_rent: 250,
      cat_loan: 180, cat_subs: 10, cat_shopping: 35, cat_health: 15, cat_family: 30, cat_entertainment: 25 };
    Object.keys(budgets).forEach(function (id) { var cat = getCategory(state, id); if (cat && !cat.budget) cat.budget = round(budgets[id], c); });

    // gold prices (JOD per gram, illustrative; the user updates them)
    s.goldPrices = { 24: round(93.5, c), 21: round(81.8, c), 18: round(70.1, c) };
    s.goldPricesUpdated = today;

    // goals (created at `from`, so progress status is meaningful)
    var created = localNoonStamp(from);
    [['demo_goal_laptop', L('Laptop', 'لابتوب'), '💻', 600, addMonths(today, 2), null],
     ['demo_goal_hajj', L('Hajj / Umrah fund', 'صندوق الحج والعمرة'), '🕋', 3500, addMonths(today, 24), null],
     ['demo_goal_emergency', L('Emergency fund', 'صندوق الطوارئ'), '🛟', 2000, null, 50]
    ].forEach(function (g) {
      if (findById(state.goals, g[0])) return;
      var goal = { id: g[0], name: g[1], icon: g[2], target: round(g[3], c), created: created, archived: false, walletId: 'w_bank' };
      if (g[4]) goal.deadline = g[4];
      if (g[5]) goal.autoMonthly = round(g[5], c);
      state.goals.push(goal);
    });
    [['demo_gtx_laptop_1', 'demo_goal_laptop', 70, addDays(from, 3)], ['demo_gtx_laptop_2', 'demo_goal_laptop', 50, addDays(from, 33)],
     ['demo_gtx_hajj_1', 'demo_goal_hajj', 300, addDays(from, 1)], ['demo_gtx_hajj_2', 'demo_goal_hajj', 100, addDays(from, 31)]
    ].forEach(function (x) {
      if (x[3] <= today && !findById(state.goalTx, x[0])) state.goalTx.push({ id: x[0], goalId: x[1], amount: round(x[2], c), date: x[3],
        note: L('Saved from salary', 'توفير من الراتب'), walletId: 'w_bank' });
    });

    // recurring: salaries, rent, internet, emergency auto-saving
    var recs = [
      { id: 'demo_rec_salary_omar', type: 'income', catId: 'cat_salary', amount: 650, day: 1, walletId: 'w_bank', memberId: OMAR, note: L('Omar salary', 'راتب عمر') },
      { id: 'demo_rec_salary_sara', type: 'income', catId: 'cat_salary', amount: 480, day: 1, walletId: 'w_bank', memberId: SARA, note: L('Sara salary', 'راتب سارة') },
      { id: 'demo_rec_rent', type: 'expense', catId: 'cat_rent', amount: 250, day: 2, walletId: 'w_bank', memberId: OMAR, note: L('Apartment rent', 'إيجار الشقة') },
      { id: 'demo_rec_internet', type: 'expense', catId: 'cat_bills', amount: 25, day: 10, walletId: 'w_bank', memberId: SARA, note: L('Home fiber internet', 'إنترنت فايبر للبيت') },
      { id: 'demo_rec_emergency', kind: 'goal', goalId: 'demo_goal_emergency', amount: 50, day: 2, walletId: 'w_bank', note: L('Emergency fund', 'صندوق الطوارئ') }
    ];
    recs.forEach(function (r) {
      if (findById(state.recurring, r.id)) return;
      var rec = { id: r.id, kind: r.kind || 'tx', type: r.type || null, catId: r.catId || null, amount: round(r.amount, c), note: r.note,
        freq: 'monthly', day: r.day, walletId: r.walletId, nextDate: firstOccurrence('monthly', r.day, from), remainingCount: null, active: true };
      if (r.memberId) rec.memberId = r.memberId;
      if (r.goalId) rec.goalId = r.goalId;
      state.recurring.push(rec);
    });

    // car loan 180 × 48, started ~10 months before the demo window, paid on the 5th
    if (!findById(state.loans, 'demo_loan_car')) {
      var loanStart = fmt(req(addMonths(from, -10)).y, req(addMonths(from, -10)).m, 5);
      var nd = loanStart, paid = 0;
      while (nd < from) { paid++; nd = nextOccurrence({ freq: 'monthly', day: 5 }, nd); }
      state.recurring.push({ id: 'demo_rec_car', kind: 'tx', type: 'expense', catId: 'cat_loan', amount: round(180, c),
        note: L('Car loan installment', 'قسط السيارة'), freq: 'monthly', day: 5, walletId: 'w_bank', memberId: OMAR,
        nextDate: nd, remainingCount: 48 - paid, active: true, loanId: 'demo_loan_car' });
      state.loans.push({ id: 'demo_loan_car', name: L('Car loan', 'قرض السيارة'), lender: L('Arab Bank', 'البنك العربي'),
        monthlyPayment: round(180, c), totalMonths: 48, startDate: loanStart, walletId: 'w_bank', catId: 'cat_loan', recurringId: 'demo_rec_car' });
    }
    postDueRecurring(state, today);

    // day-to-day spending (deterministic per todayIso)
    var rnd = mulberry32(fnv1a('demo' + today));
    var amt = function (lo, hi) { return round(Math.round((lo + rnd() * (hi - lo)) * 20) / 20, c); }; // 0.050 JOD steps
    var pick = function (arr) { return arr[Math.floor(rnd() * arr.length)]; };
    var who = function () { return rnd() < 0.55 ? OMAR : SARA; };
    var n = 0;
    var put = function (date, catId, amount, note, walletId, memberId) {
      addTx(state, { id: 'demo_tx_' + date + '_' + (n++), type: 'expense', amount: amount, catId: catId, note: note,
        date: date, walletId: walletId, memberId: memberId || who() });
    };
    var move = function (date, fromW, toW, amount, note, memberId) {
      addTransfer(state, { id: 'demo_tr_' + date + '_' + (n++), fromWalletId: fromW, toWalletId: toW, amount: amount, date: date, note: note, memberId: memberId });
    };
    for (var d = from; d <= today; d = addDays(d, 1)) {
      n = 0;
      var dow = dayOfWeek(d), dom = req(d).d; // Jordan work week: Sun(0)–Thu(4); weekend Fri(5)/Sat(6)
      if (dom === 3 || dom === 17) move(d, 'w_bank', 'w_cash', round(100, c), L('ATM withdrawal', 'سحب من الصراف'), OMAR);
      if (dom === 4) move(d, 'w_bank', 'demo_w_cliq', round(30, c), L('Top-up CliQ', 'تعبئة كليك'), SARA);
      if (dow === 5 || dow === 2) put(d, 'cat_groceries', amt(12, 26), pick([L('Supermarket', 'مشتريات السوبرماركت'), L('Vegetables & fruit', 'خضار وفواكه'), L('Weekly groceries', 'مقاضي الأسبوع')]), 'w_bank');
      if (rnd() < 0.3) put(d, 'cat_fastfood', amt(2, 5.5), pick([L('Falafel & hummus', 'فلافل وحمص'), L('Shawarma', 'شاورما'), L('Mansaf sandwich', 'ساندويش'), L('Zinger meal', 'وجبة زنجر')]), 'w_cash');
      if (rnd() < 0.5) put(d, 'cat_coffee', amt(0.75, 2), pick([L('Coffee', 'قهوة'), L('Karak tea', 'شاي كرك'), L('Nescafe on the way', 'نسكافيه عالطريق')]), 'demo_w_cliq');
      if (dow <= 4 && rnd() < 0.6) put(d, 'cat_transport', amt(1, 3), pick([L('Taxi', 'تكسي'), L('Bus', 'باص'), L('Ride to work', 'توصيلة للدوام')]), 'w_cash');
      if (dom === 6) put(d, 'cat_bills', round(8, c), L('Mobile top-up', 'شحن رصيد الموبايل'), 'w_cash', OMAR);
      if (dom === 15) put(d, 'cat_bills', amt(18, 28), L('Electricity bill', 'فاتورة الكهرباء'), 'w_bank', SARA);
      if (dom === 12) put(d, 'cat_subs', round(6, c), L('Streaming subscription', 'اشتراك منصة أفلام'), 'w_bank', SARA);
      if (dow === 5 && rnd() < 0.4) put(d, 'cat_family', amt(5, 12), pick([L('Knafeh for family visit', 'كنافة لزيارة الأهل'), L('Sweets for parents', 'حلويات للأهل')]), 'w_cash');
      if (dow === 4 && rnd() < 0.4) put(d, 'cat_entertainment', amt(4, 9), pick([L('Coffee with friends', 'قعدة مع الأصحاب'), L('Cinema', 'سينما')]), 'w_cash');
      if (rnd() < 0.05) put(d, 'cat_shopping', amt(8, 25), pick([L('Clothes', 'ملابس'), L('Household items', 'أغراض للبيت')]), 'w_bank');
      if (rnd() < 0.04) put(d, 'cat_health', amt(3, 10), L('Pharmacy', 'صيدلية'), 'w_cash');
    }

    // debts: Ahmad owes 50 (overdue), I owe Khaled 20
    if (!findById(state.debts, 'demo_debt_ahmad')) state.debts.push({ id: 'demo_debt_ahmad', person: L('Ahmad', 'أحمد'), phone: '0790000000',
      direction: 'lent', amount: round(50, c), date: addDays(today, -40), dueDate: addDays(today, -10), note: L('Lent for car repair', 'دين لتصليح السيارة'),
      walletId: 'w_cash', closed: false });
    if (!findById(state.debts, 'demo_debt_khaled')) state.debts.push({ id: 'demo_debt_khaled', person: L('Khaled', 'خالد'), phone: '',
      direction: 'borrowed', amount: round(20, c), date: addDays(today, -12), dueDate: addDays(today, 10), note: L('Paid for my lunch', 'دفع عني الغدا'),
      walletId: 'w_cash', closed: false });

    // assets
    if (!findById(state.assets, 'demo_asset_gold')) state.assets.push({ id: 'demo_asset_gold', kind: 'gold', name: L('Wedding gold', 'ذهب العرس'),
      grams: 30, karat: 21, date: addMonths(today, -30), note: '' });
    if (!findById(state.assets, 'demo_asset_flat')) state.assets.push({ id: 'demo_asset_flat', kind: 'property', name: L('Apartment', 'الشقة'),
      value: round(60000, c), purchaseValue: round(52000, c), date: addMonths(today, -60), note: L('Family apartment (estimate)', 'شقة العائلة (تقدير)') });

    var out = {};
    COLLECTIONS.forEach(function (k) { out[k] = state[k].length - before[k]; });
    return out;
  }

  return {
    DomainError: DomainError, ERROR_CODES: ERROR_CODES, BRIEFING_KEYS: BRIEFING_KEYS, CURRENCIES: CURRENCIES,
    STATE_VERSION: STATE_VERSION,
    uid: uid, todayISO: todayISO, addDays: addDays, addMonths: addMonths, monthRange: monthRange,
    isISODate: isISODate, dayOfWeek: dayOfWeek, daysBetween: daysBetween,
    round: round, decimals: decimals, toMinor: toMinor, fromMinor: fromMinor, sumAmounts: sumAmounts,
    parseAmount: parseAmount, evalExpr: evalExpr,
    defaultState: defaultState, migrate: migrate, getCategory: getCategory, categoryName: categoryName, setBudget: setBudget,
    addMember: addMember, renameMember: renameMember, setCurrentMember: setCurrentMember,
    addWallet: addWallet, updateWallet: updateWallet, archiveWallet: archiveWallet, walletBalance: walletBalance, addTransfer: addTransfer,
    addTx: addTx, updateTx: updateTx, deleteTx: deleteTx,
    monthSummary: monthSummary, safeToSpendToday: safeToSpendToday, quickPicks: quickPicks,
    addRecurring: function (state, input, todayIso) { return addRecurring(state, input, todayIso, false); },
    updateRecurring: updateRecurring, deleteRecurring: deleteRecurring, postDueRecurring: postDueRecurring,
    addGoal: addGoal, updateGoal: updateGoal, deleteGoal: deleteGoal, contribute: contribute, goalProgress: goalProgress, goalSaved: goalSaved,
    addDebt: addDebt, payDebt: payDebt, deleteDebt: deleteDebt, debtOutstanding: debtOutstanding, debtsSummary: debtsSummary,
    whatsAppReminder: whatsAppReminder,
    addAsset: addAsset, updateAsset: updateAsset, deleteAsset: deleteAsset, assetValue: assetValue, setGoldPrices: setGoldPrices,
    addInstallmentLoan: addInstallmentLoan, loanRemaining: loanRemaining, deleteLoan: deleteLoan,
    netWorth: netWorth, todayBriefing: todayBriefing,
    fnv1a: fnv1a,
    exportJSON: exportJSON, importJSON: importJSON, mergeHousehold: mergeHousehold, toCSV: toCSV, loadDemo: loadDemo
  };
});
