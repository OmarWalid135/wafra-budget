/* Zero-dependency tests for app/core.js.  Run: node tests/core.test.js */
'use strict';
var path = require('path');
var childProcess = require('child_process');
var fs = require('fs');
var Core = require(path.join(__dirname, '..', 'app', 'core.js'));

var passed = 0, failed = 0, section = '';
function group(name) { section = name; }
function ok(cond, msg) {
  if (cond) passed++;
  else { failed++; console.error('FAIL [' + section + '] ' + msg); }
}
function eq(actual, expected, msg) {
  var a = JSON.stringify(actual), e = JSON.stringify(expected);
  ok(a === e, msg + '  expected ' + e + ' got ' + a);
}
function throwsCode(fn, code, msg) {
  try { fn(); ok(false, msg + '  expected throw ' + code); }
  catch (e) { ok(e instanceof Core.DomainError && e.code === code, msg + '  expected ' + code + ' got ' + (e && (e.code || e.message))); }
}
function fresh(lang) { return Core.defaultState(lang || 'en'); }
function snap(s) { return JSON.stringify(s); }

// ------------------------------------------------------------------ ids & dates
group('uid');
var ids = {};
for (var i = 0; i < 2000; i++) ids[Core.uid()] = 1;
eq(Object.keys(ids).length, 2000, 'uid() unique over 2000 calls');

group('dates');
eq(Core.todayISO(new Date(2026, 0, 1, 0, 5)), '2026-01-01', 'todayISO uses local date just after midnight');
eq(Core.todayISO(new Date(2026, 11, 31, 23, 59)), '2026-12-31', 'todayISO local end of year');
eq(Core.addDays('2026-12-31', 1), '2027-01-01', 'addDays across year');
eq(Core.addDays('2028-02-28', 1), '2028-02-29', 'addDays leap day');
eq(Core.addDays('2026-03-01', -1), '2026-02-28', 'addDays negative');
eq(Core.addMonths('2026-01-31', 1), '2026-02-28', 'addMonths clamps Jan 31 → Feb 28');
eq(Core.addMonths('2028-01-31', 1), '2028-02-29', 'addMonths clamps to Feb 29 in leap year');
eq(Core.addMonths('2026-03-31', -1), '2026-02-28', 'addMonths negative clamps');
eq(Core.addMonths('2026-11-15', 14), '2028-01-15', 'addMonths over year boundary');
eq(Core.monthRange('2028-02-10'), { from: '2028-02-01', to: '2028-02-29' }, 'monthRange leap Feb');
throwsCode(function () { Core.addDays('2026-02-30', 1); }, 'err_date', 'invalid date rejected');
// Amman: 21:30 UTC on Dec 7 is 00:30 Dec 8 local; toISOString would say Dec 7.
try {
  var out = childProcess.execFileSync(process.execPath, ['-e',
    'var C=require(' + JSON.stringify(path.join(__dirname, '..', 'app', 'core.js')) + ');' +
    'process.stdout.write(C.todayISO(new Date(Date.UTC(2026,11,7,21,30))))'],
    { env: Object.assign({}, process.env, { TZ: 'Asia/Amman' }) }).toString();
  eq(out, '2026-12-08', 'todayISO in Asia/Amman just after midnight (not the UTC date)');
} catch (e) { ok(false, 'Amman TZ child process failed: ' + e.message); }

// ------------------------------------------------------------------ money
group('money');
eq(Core.round(1.0005, 'JOD'), 1.001, 'JOD rounds to 3 dp');
eq(Core.round(1.005, 'USD'), 1.01, 'USD rounds to 2 dp (no float bug)');
eq(Core.round(2.3456, 'KWD'), 2.346, 'KWD 3 dp');
eq(Core.decimals('EGP'), 2, 'EGP 2 dp');
eq(Core.toMinor(1.5, 'JOD'), 1500, 'toMinor JOD ×1000');
eq(Core.toMinor(1.5, 'USD'), 150, 'toMinor USD ×100');
eq(Core.fromMinor(300, 'JOD'), 0.3, 'fromMinor');
eq(Core.sumAmounts([0.1, 0.2], 'JOD'), 0.3, '0.1 + 0.2 = exactly 0.3 (minor units)');
eq(Core.sumAmounts([Core.parseAmount('٠٫١٠٠'), Core.parseAmount('٠٫٢٠٠')], 'JOD'), 0.3, '٠٫١٠٠ + ٠٫٢٠٠ = 0.300 JOD');
eq(Core.parseAmount('١٢٣٫٤٥٦', 'JOD'), 123.456, 'parseAmount Arabic-Indic digits + ٫');
eq(Core.parseAmount('۱۲٫۵', 'JOD'), 12.5, 'parseAmount Persian digits');
eq(Core.parseAmount('١٬٢٣٤٫٥', 'JOD'), 1234.5, 'parseAmount Arabic thousands separator');
eq(Core.parseAmount('1,234.50', 'USD'), 1234.5, 'parseAmount comma thousands');
eq(Core.parseAmount('2.500', 'USD'), 2.5, 'trailing zeros are not excess precision');
throwsCode(function () { Core.parseAmount('1.2345', 'JOD'); }, 'err_amount', 'excess precision JOD rejected');
throwsCode(function () { Core.parseAmount('1.234', 'USD'); }, 'err_amount', 'excess precision USD rejected');
throwsCode(function () { Core.parseAmount('1,5'); }, 'err_amount', 'ambiguous "1,5" rejected');
throwsCode(function () { Core.parseAmount('12a'); }, 'err_amount', 'malformed rejected');
throwsCode(function () { Core.parseAmount('-5'); }, 'err_amount', 'negative rejected');
throwsCode(function () { Core.parseAmount('2000000000'); }, 'err_amount', 'out of range rejected');
throwsCode(function () { Core.parseAmount(''); }, 'err_amount', 'empty rejected');

group('evalExpr');
eq(Core.evalExpr('3.5+2.25'), 5.75, 'addition with decimals');
eq(Core.evalExpr('12×3'), 36, '× symbol');
eq(Core.evalExpr('2+3×4'), 14, 'precedence × over +');
eq(Core.evalExpr('10−4÷2'), 8, '− and ÷ symbols with precedence');
eq(Core.evalExpr('10-4-3'), 3, 'left associative minus');
eq(Core.evalExpr('8/4/2'), 1, 'left associative divide');
eq(Core.evalExpr('0.1+0.2'), 0.3, 'float cleanup 0.1+0.2');
eq(Core.evalExpr('٣٫٥ + ٢'), 5.5, 'Arabic digits in expression');
eq(Core.evalExpr('-2+5'), 3, 'unary minus');
eq(Core.evalExpr('(2+3)*4'), 20, 'parentheses');
eq(Core.evalExpr('1,000+1'), 1001, 'thousands separator in expression');
['', '3+', '2**3', '1/0', 'abc', '2;alert(1)', '1..2', '(1+2', 'process.exit()'].forEach(function (x) {
  throwsCode(function () { Core.evalExpr(x); }, 'err_expr', 'evalExpr rejects ' + JSON.stringify(x));
});

// ------------------------------------------------------------------ state & migrate
group('defaultState');
var s0 = Core.defaultState('ar');
eq(s0.version, 2, 'defaultState is v2');
eq(s0.settings.lang, 'ar', 'default Arabic');
eq(s0.settings.currency, 'JOD', 'default JOD');
eq(s0.wallets.map(function (w) { return w.id; }), ['w_cash', 'w_bank'], 'default wallets Cash + Bank');
var food = Core.getCategory(s0, 'cat_food');
ok(food.name.en === 'Food' && /[؀-ۿ]/.test(food.name.ar), 'category names have en + real Arabic');
eq(Core.getCategory(s0, 'cat_rent').kind, 'monthly', 'Rent kind monthly');
eq(Core.getCategory(s0, 'cat_coffee').kind, 'daily', 'Coffee kind daily');
ok(['cat_fastfood', 'cat_groceries', 'cat_loan', 'cat_subs', 'cat_salary', 'cat_side', 'cat_gift'].every(function (id) { return Core.getCategory(s0, id); }), 'v2 default categories present');

group('migrate');
var v1 = { version: 1, settings: { lang: 'en', currency: 'JOD', proCode: '', onboarded: true },
  categories: [{ id: 'cat_food', type: 'expense', name: { en: 'Food', ar: 'طعام' }, icon: '🍔', budget: 100, archived: false },
    { id: 'cat_salary', type: 'income', name: { en: 'Salary', ar: 'الراتب' }, icon: '💼', budget: 0, archived: false }],
  tx: [{ id: 't1', type: 'expense', amount: 5, catId: 'cat_food', note: '', date: '2026-11-02', created: '2026-11-02T08:00:00.000Z' }],
  recurring: [{ id: 'r1', type: 'income', amount: 650, catId: 'cat_salary', note: '', freq: 'monthly', day: 1, nextDate: '2026-12-01', active: true }],
  goals: [], goalTx: [] };
var m1 = Core.migrate(JSON.parse(JSON.stringify(v1)));
eq(m1.version, 2, 'migrate sets version 2');
eq(m1.tx[0].walletId, 'w_cash', 'migrate puts v1 tx in Cash');
eq(m1.settings.members.length, 1, 'migrate adds one member');
ok(Array.isArray(m1.debts) && Array.isArray(m1.assets) && Array.isArray(m1.loans) && Array.isArray(m1.debtPayments), 'migrate adds new collections');
eq(Core.getCategory(m1, 'cat_food').budget, 100, 'migrate keeps budgets');
ok(Core.getCategory(m1, 'cat_coffee') && Core.getCategory(m1, 'cat_food').kind === 'daily', 'migrate adds new categories and kinds');
eq(m1.recurring[0].kind, 'tx', 'migrate sets recurring kind');
var m1snap = snap(m1);
eq(snap(Core.migrate(m1)), m1snap, 'migrate is idempotent');

// ------------------------------------------------------------------ transactions
group('addTx');
var s = fresh();
var t = Core.addTx(s, { id: 'x1', type: 'expense', amount: '2.750', catId: 'cat_food', date: '2026-12-01' });
eq(t.amount, 2.75, 'addTx parses amount');
eq(t.walletId, 'w_cash', 'addTx default wallet');
eq(t.memberId, 'm_me', 'addTx default member');
eq(Core.addTx(s, { id: 'x1', type: 'expense', amount: 9, catId: 'cat_food', date: '2026-12-01' }), null, 'same id twice → null');
eq(s.tx.length, 1, 'idempotent: no duplicate');
throwsCode(function () { Core.addTx(s, { type: 'expense', amount: 0, catId: 'cat_food' }); }, 'err_amount', 'amount 0 rejected');
throwsCode(function () { Core.addTx(s, { type: 'expense', amount: 1, catId: 'nope' }); }, 'err_category', 'unknown category');
throwsCode(function () { Core.addTx(s, { type: 'expense', amount: 1, catId: 'cat_salary' }); }, 'err_category', 'type/category mismatch');
throwsCode(function () { Core.addTx(s, { type: 'bogus', amount: 1, catId: 'cat_food' }); }, 'err_type', 'bad type');
throwsCode(function () { Core.addTx(s, { type: 'expense', amount: 1, catId: 'cat_food', walletId: 'w_x' }); }, 'err_wallet', 'unknown wallet');
throwsCode(function () { Core.addTx(s, { type: 'expense', amount: 1, catId: 'cat_food', date: '2026-13-01' }); }, 'err_date', 'bad date');
eq(Core.addTx(s, { type: 'expense', amount: 1.0004, catId: 'cat_food', date: '2026-12-01' }).amount, 1, 'numeric amounts round to JOD');
var su = fresh(); su.settings.currency = 'USD';
eq(Core.addTx(su, { type: 'expense', amount: 1.006, catId: 'cat_food', date: '2026-12-01' }).amount, 1.01, 'USD tx rounds to 2 dp');

group('updateTx/deleteTx');
Core.updateTx(s, 'x1', { amount: 3, note: 'lunch', walletId: 'w_bank' });
eq([s.tx[0].amount, s.tx[0].note, s.tx[0].walletId], [3, 'lunch', 'w_bank'], 'updateTx patches');
throwsCode(function () { Core.updateTx(s, 'x1', { catId: 'cat_salary' }); }, 'err_category', 'updateTx validates');
eq(s.tx[0].catId, 'cat_food', 'failed update leaves tx unchanged');
throwsCode(function () { Core.updateTx(s, 'zzz', { amount: 1 }); }, 'err_not_found', 'updateTx unknown id');
eq(Core.deleteTx(s, 'x1'), true, 'deleteTx true');
eq(Core.deleteTx(s, 'x1'), false, 'deleteTx again false');

// ------------------------------------------------------------------ wallets
group('wallets');
s = fresh();
ok((function () { var c = JSON.parse(JSON.stringify(s)); return Core.addWallet(c, { name: 'CliQ', kind: 'ewallet' }); })(), 'no limit: 3rd wallet');
var cliq = Core.addWallet(s, { name: 'CliQ', kind: 'ewallet', openingBalance: '10' });
throwsCode(function () { Core.addWallet(s, { name: 'X', kind: 'safe' }); }, 'err_wallet', 'bad wallet kind');
Core.updateWallet(s, cliq.id, { name: 'CliQ wallet' });
eq(Core.getCategory(s, 'cat_food') !== null && s.wallets[2].name, 'CliQ wallet', 'updateWallet');
Core.updateWallet(s, 'w_bank', { openingBalance: 1000 });
// every movement type
Core.addTx(s, { type: 'income', amount: 500, catId: 'cat_salary', walletId: 'w_bank', date: '2026-12-01' });
Core.addTx(s, { type: 'expense', amount: 120.5, catId: 'cat_groceries', walletId: 'w_bank', date: '2026-12-02' });
Core.addTransfer(s, { fromWalletId: 'w_bank', toWalletId: 'w_cash', amount: 100, date: '2026-12-03' });
Core.addTransfer(s, { fromWalletId: 'w_cash', toWalletId: cliq.id, amount: 20, date: '2026-12-03' });
var gl = Core.addGoal(s, { name: 'Laptop', target: 600 });
Core.contribute(s, gl.id, 50, '2026-12-04', 'w_bank');
Core.contribute(s, gl.id, -10, '2026-12-05', 'w_bank');
var dl = Core.addDebt(s, { person: 'Ahmad', direction: 'lent', amount: 40, date: '2026-12-05', walletId: 'w_cash' });
Core.payDebt(s, dl.id, 15, '2026-12-06', 'w_cash');
var db = Core.addDebt(s, { person: 'Khaled', direction: 'borrowed', amount: 30, date: '2026-12-05', walletId: 'w_bank' });
Core.payDebt(s, db.id, 10, '2026-12-07');
// bank: 1000 + 500 − 120.5 − 100 − 50 + 10 + 30 − 10 = 1259.5
eq(Core.walletBalance(s, 'w_bank'), 1259.5, 'bank: opening+income−expense−transfer−deposit+withdraw+borrowed−repaid');
// cash: 0 + 100 − 20 − 40 + 15 = 55
eq(Core.walletBalance(s, 'w_cash'), 55, 'cash: transfer in/out, lent, repayment received');
eq(Core.walletBalance(s, cliq.id), 30, 'cliq: opening + transfer in');
eq(Core.walletBalance(s, 'w_bank', '2026-12-02'), 1379.5, 'walletBalance asOf date');
throwsCode(function () { Core.addTransfer(s, { fromWalletId: 'w_cash', toWalletId: 'w_cash', amount: 1 }); }, 'err_wallet', 'transfer to same wallet');
var ms = Core.monthSummary(s, '2026-12-10');
eq([ms.income, ms.expense], [500, 120.5], 'transfers excluded from monthSummary');
Core.archiveWallet(s, cliq.id);
ok(s.wallets[2].archived, 'archiveWallet');
var s1w = fresh(); Core.archiveWallet(s1w, 'w_bank');
throwsCode(function () { Core.archiveWallet(s1w, 'w_cash'); }, 'err_wallet', 'cannot archive the last wallet');

group('checklist #2 figures');
s = fresh();
Core.addTx(s, { type: 'income', amount: 100, catId: 'cat_salary', date: '2026-12-01' });
Core.addTx(s, { type: 'expense', amount: 20, catId: 'cat_food', date: '2026-12-02' });
var gsav = Core.addGoal(s, { name: 'Savings', target: 1000 });
Core.contribute(s, gsav.id, 10, '2026-12-03', 'w_cash');
var nw = Core.netWorth(s, '2026-12-31');
eq([Core.monthSummary(s, '2026-12-01').expense, nw.goals, nw.wallets, nw.total], [20, 10, 70, 80], 'income 100, spent 20, saved 10 → expenses 20, savings 10, funds 80');
Core.deleteTx(s, s.tx[1].id);
eq(Core.netWorth(s, '2026-12-31').total, 100, 'delete updates every figure');

// ------------------------------------------------------------------ members
group('members');
s = fresh();
ok((function () { var c = JSON.parse(JSON.stringify(s)); return Core.addMember(c, 'Sara'); })(), 'no limit: 2nd member');
var sara = Core.addMember(s, 'Sara');
throwsCode(function () { Core.addMember(s, '  '); }, 'err_member', 'empty member name');
Core.renameMember(s, sara.id, 'Sara A.');
Core.setCurrentMember(s, sara.id);
eq(Core.addTx(s, { type: 'expense', amount: 5, catId: 'cat_coffee', date: '2026-12-01' }).memberId, sara.id, 'tx defaults to current member');

// ------------------------------------------------------------------ summaries
group('monthSummary');
s = fresh();
var omar = 'm_me', sara2 = Core.addMember(s, 'Sara').id;
Core.setBudget(s, 'cat_food', 100);
Core.setBudget(s, 'cat_rent', 250);
Core.addTx(s, { type: 'expense', amount: 250, catId: 'cat_rent', date: '2026-12-02', memberId: omar });
Core.addTx(s, { type: 'expense', amount: 30, catId: 'cat_food', date: '2026-12-03', memberId: sara2 });
Core.addTx(s, { type: 'expense', amount: 0.1, catId: 'cat_coffee', date: '2026-12-03', memberId: sara2 });
Core.addTx(s, { type: 'expense', amount: 0.2, catId: 'cat_coffee', date: '2026-12-04', memberId: sara2 });
Core.addTx(s, { type: 'income', amount: 650, catId: 'cat_salary', date: '2026-12-01' });
Core.addTx(s, { type: 'expense', amount: 99, catId: 'cat_food', date: '2026-11-30' });
ms = Core.monthSummary(s, '2026-12-15');
eq([ms.income, ms.expense, ms.net], [650, 280.3, 369.7], 'income/expense/net exact');
eq(ms.byCategory.map(function (b) { return b.catId; }), ['cat_rent', 'cat_food', 'cat_coffee'], 'byCategory sorted by spent desc');
eq(ms.byCategory[1].pct, 30, 'pct = spent/budget %');
eq(ms.byCategory[2].pct, null, 'pct null without budget');
eq([ms.totalBudget, ms.budgetLeft], [350, 69.7], 'totalBudget & budgetLeft');
eq([ms.daily.spent, ms.monthly.spent], [30.3, 250], 'daily vs monthly split by category kind');
eq(ms.byMember, [{ memberId: 'm_me', spent: 250 }, { memberId: sara2, spent: 30.3 }], 'byMember');

group('safeToSpendToday');
// budget 350, spent 280.3 by Dec 4; Dec 10 → 22 days left incl. today → 69.7/22 = 3.168…
eq(Core.safeToSpendToday(s, '2026-12-10'), 3.168, 'budget-based allowance (floored to fils)');
Core.addTx(s, { type: 'expense', amount: 500, catId: 'cat_shopping', date: '2026-12-05' });
eq(Core.safeToSpendToday(s, '2026-12-10'), 0, 'never negative when over budget');
var sn = fresh();
Core.addTx(sn, { type: 'income', amount: 310, catId: 'cat_salary', date: '2026-12-01' });
Core.addTx(sn, { type: 'expense', amount: 10, catId: 'cat_food', date: '2026-12-01' });
eq(Core.safeToSpendToday(sn, '2026-12-02'), 10, 'no budget: (income − expense) / days left');
Core.addTx(sn, { type: 'expense', amount: 400, catId: 'cat_food', date: '2026-12-02' });
eq(Core.safeToSpendToday(sn, '2026-12-02'), 0, 'no budget: never negative');

group('quickPicks');
s = fresh();
var T = '2026-12-08';
[['cat_coffee', 1.5, '2026-12-01'], ['cat_coffee', 1.5, '2026-12-02'], ['cat_coffee', 1.5, '2026-12-03'],
 ['cat_food', 3, '2026-12-01'], ['cat_food', 3, '2026-12-05'],
 ['cat_transport', 2, '2026-12-02'], ['cat_transport', 2, '2026-12-07'],
 ['cat_shopping', 20, '2026-12-06'], ['cat_health', 5, '2026-09-01'], ['cat_health', 5, '2026-09-02']
].forEach(function (r) { Core.addTx(s, { type: 'expense', catId: r[0], amount: r[1], date: r[2] }); });
Core.addTransfer(s, { fromWalletId: 'w_bank', toWalletId: 'w_cash', amount: 50, date: T });
var qp = Core.quickPicks(s, 6, T);
eq(qp.map(function (q) { return q.catId; }), ['cat_coffee', 'cat_transport', 'cat_food', 'cat_shopping'], 'frequency then most recent; >60 days and transfers excluded');
eq(qp[0], { type: 'expense', catId: 'cat_coffee', amount: 1.5 }, 'quickPick shape');
eq(Core.quickPicks(s, 2, T).length, 2, 'quickPicks n');

// ------------------------------------------------------------------ recurring
group('recurring');
s = fresh();
var rent = Core.addRecurring(s, { type: 'expense', amount: 250, catId: 'cat_rent', freq: 'monthly', day: 5, walletId: 'w_bank' }, '2026-09-10');
eq(rent.nextDate, '2026-10-05', 'nextDate = next occurrence ≥ today');
var p1 = Core.postDueRecurring(s, '2026-12-20');
eq(p1.map(function (x) { return x.date; }), ['2026-10-05', '2026-11-05', '2026-12-05'], 'catch-up posts 3 missed months');
eq(p1[0].id, 'rec_' + rent.id + '_2026-10-05', 'deterministic id');
eq(Core.postDueRecurring(s, '2026-12-20').length, 0, 'second run posts nothing');
eq(s.tx.length, 3, 'no duplicates after running twice');
eq(rent.nextDate, '2027-01-05', 'nextDate advanced');
// even if nextDate is rewound (e.g. an old copy), ids prevent duplicates
rent.nextDate = '2026-10-05';
Core.postDueRecurring(s, '2026-12-20');
eq(s.tx.length, 3, 'rewound nextDate still no duplicates');

group('recurring anchor day');
s = fresh();
var r31 = Core.addRecurring(s, { type: 'expense', amount: 10, catId: 'cat_subs', freq: 'monthly', startDate: '2028-01-31' }, '2028-01-31');
eq(r31.day, 31, 'anchor day from startDate');
Core.postDueRecurring(s, '2028-05-01');
eq(s.tx.map(function (x) { return x.date; }), ['2028-01-31', '2028-02-29', '2028-03-31', '2028-04-30'], 'Jan 31 → Feb 29 (leap) → Mar 31 → Apr 30, no drift');
var s27 = fresh();
Core.addRecurring(s27, { type: 'expense', amount: 10, catId: 'cat_subs', freq: 'monthly', day: 31 }, '2027-01-31');
Core.postDueRecurring(s27, '2027-03-31');
eq(s27.tx.map(function (x) { return x.date; }), ['2027-01-31', '2027-02-28', '2027-03-31'], 'non-leap Feb 28 then back to 31');
throwsCode(function () { Core.addRecurring(fresh(), { type: 'expense', amount: 1, catId: 'cat_rent', freq: 'monthly', day: 32 }); }, 'err_recurring', 'day 32 rejected');
throwsCode(function () { Core.addRecurring(fresh(), { type: 'expense', amount: 1, catId: 'cat_rent', freq: 'yearly', day: 1 }); }, 'err_recurring', 'bad freq');

group('recurring weekly / edit / no limits');
s = fresh();
var wk = Core.addRecurring(s, { type: 'expense', amount: 5, catId: 'cat_family', freq: 'weekly', day: 5 }, '2026-12-01'); // Friday
eq(wk.nextDate, '2026-12-04', 'weekly next Friday');
Core.postDueRecurring(s, '2026-12-18');
eq(s.tx.length, 3, 'weekly catch-up 3 Fridays');
Core.updateRecurring(s, wk.id, { amount: 7 }, '2026-12-18');
Core.postDueRecurring(s, '2026-12-25');
eq(s.tx.map(function (x) { return x.amount; }), [5, 5, 5, 7], 'edit affects only future occurrences');
Core.updateRecurring(s, wk.id, { active: false });
eq(Core.postDueRecurring(s, '2027-01-31').length, 0, 'inactive rule posts nothing');
eq(Core.deleteRecurring(s, wk.id), true, 'deleteRecurring');
eq(s.tx.length, 4, 'deleteRecurring keeps posted tx');
s = fresh();
for (i = 0; i < 3; i++) Core.addRecurring(s, { type: 'expense', amount: 1, catId: 'cat_bills', freq: 'monthly', day: 1 }, '2026-12-01');
ok((function () { var c = JSON.parse(JSON.stringify(s)); return Core.addRecurring(c, { type: 'expense', amount: 1, catId: 'cat_bills', freq: 'monthly', day: 1 }); })(), 'no limit: 4th recurring');
ok(Core.addRecurring(s, { type: 'expense', amount: 1, catId: 'cat_bills', freq: 'monthly', day: 1 }, '2026-12-01'), '4th recurring allowed (no entitlement)');

group('recurring remainingCount');
s = fresh();
var inst = Core.addRecurring(s, { type: 'expense', amount: 100, catId: 'cat_loan', freq: 'monthly', day: 1, remainingCount: 2 }, '2026-10-01');
Core.postDueRecurring(s, '2027-03-01');
eq(s.tx.length, 2, 'stops after remainingCount');
eq([inst.remainingCount, inst.active], [0, false], 'decremented to 0 and deactivated');

// ------------------------------------------------------------------ installment loans
group('loans');
s = fresh();
var loan = Core.addInstallmentLoan(s, { name: 'Car loan', lender: 'Arab Bank', monthlyPayment: 180, totalMonths: 48, startDate: '2026-12-05', walletId: 'w_bank' }, '2026-12-01');
var lrec = s.recurring.filter(function (r) { return r.id === loan.recurringId; })[0];
eq([lrec.catId, lrec.remainingCount, lrec.nextDate, lrec.loanId], ['cat_loan', 48, '2026-12-05', loan.id], 'loan creates installment recurring');
eq(Core.loanRemaining(s, loan.id), 8640, 'loanRemaining = 180 × 48');
Core.postDueRecurring(s, '2027-02-10');
eq(Core.loanRemaining(s, loan.id), 8100, 'after 3 installments: 180 × 45');
eq(Core.walletBalance(s, 'w_bank'), -540, 'installments leave the wallet');
var old = Core.addInstallmentLoan(s, { name: 'Phone', monthlyPayment: 20, totalMonths: 12, startDate: '2026-06-15' }, '2026-12-01');
eq(Core.loanRemaining(s, old.id), 20 * 6, 'past installments before today assumed paid');
throwsCode(function () { Core.addInstallmentLoan(s, { name: 'X', monthlyPayment: 10, totalMonths: 0, startDate: '2026-12-01' }); }, 'err_loan', 'totalMonths 0 rejected');
eq(Core.deleteLoan(s, old.id), true, 'deleteLoan');

// ------------------------------------------------------------------ goals
group('goals');
s = fresh();
var g1 = Core.addGoal(s, { name: 'Laptop', icon: '💻', target: '600', deadline: '2027-06-08' });
Core.addGoal(s, { name: 'Umrah', target: 3000 });
ok((function () { var c = JSON.parse(JSON.stringify(s)); return Core.addGoal(c, { name: 'Third', target: 100 }); })(), 'no limit: 3rd goal');
throwsCode(function () { Core.addGoal(fresh(), { name: '', target: 100 }); }, 'err_goal', 'empty goal name');
throwsCode(function () { Core.addGoal(fresh(), { name: 'x', target: 0 }); }, 'err_goal', 'target 0');
g1.created = new Date(2026, 5, 8, 12).toISOString(); // started 2026-06-08 → 12-month goal
Core.contribute(s, g1.id, 150, '2026-12-01');
throwsCode(function () { Core.contribute(s, g1.id, -200); }, 'err_withdraw_exceeds', 'cannot withdraw below 0');
Core.contribute(s, g1.id, '-30', '2026-12-02');
var gp = Core.goalProgress(s, g1.id, '2026-12-08');
eq([gp.saved, gp.remaining, gp.pct, gp.monthsLeft, gp.monthlyNeeded], [120, 480, 20, 6, 80], 'goalProgress basics');
eq(gp.expectedByNow, 300.822, 'expectedByNow = target × elapsed/total (183/365 days)');
eq([gp.status, gp.milestone], ['behind', 0], 'behind status');
Core.contribute(s, g1.id, 200, '2026-12-08');
gp = Core.goalProgress(s, g1.id, '2026-12-08');
eq([gp.status, gp.milestone], ['on_track', 50], 'on track; milestone 50');
Core.contribute(s, g1.id, 280, '2026-12-08');
gp = Core.goalProgress(s, g1.id, '2026-12-08');
eq([gp.status, gp.milestone, gp.pct, gp.remaining], ['done', 100, 100, 0], 'done');
eq(Core.goalProgress(s, s.goals[1].id, '2026-12-08').status, 'no_deadline', 'no deadline status');
eq(Core.goalProgress(s, s.goals[1].id, '2026-12-08').monthlyNeeded, null, 'monthlyNeeded null without deadline');
Core.updateGoal(s, g1.id, { name: 'MacBook' });
eq(g1.name, 'MacBook', 'updateGoal');

group('goal auto-monthly');
s = fresh();
var ef = Core.addGoal(s, { name: 'Emergency', target: 2000, autoMonthly: 50, walletId: 'w_bank', autoDay: 2 }, '2026-10-01');
Core.postDueRecurring(s, '2026-12-08');
Core.postDueRecurring(s, '2026-12-08');
eq(s.goalTx.map(function (x) { return x.date; }), ['2026-10-02', '2026-11-02', '2026-12-02'], 'goal recurring posts goalTx, no duplicates');
eq(s.tx.length, 0, 'goal recurring posts no tx');
eq([Core.goalSaved(s, ef.id), Core.walletBalance(s, 'w_bank')], [150, -150], 'auto savings leave the wallet');
Core.updateGoal(s, ef.id, { autoMonthly: 0 });
eq(s.recurring.length, 0, 'autoMonthly 0 removes the rule');
Core.deleteGoal(s, ef.id);
eq([s.goals.length, s.goalTx.length], [0, 0], 'deleteGoal removes contributions');

// ------------------------------------------------------------------ debts
group('debts');
s = fresh();
var ah = Core.addDebt(s, { person: 'Ahmad', phone: '0791234567', direction: 'lent', amount: 50, date: '2026-10-01', dueDate: '2026-11-01', walletId: 'w_cash' });
var kh = Core.addDebt(s, { person: 'Khaled', direction: 'borrowed', amount: 20, date: '2026-12-01', dueDate: '2026-12-20' });
Core.addDebt(s, { person: 'Ali', direction: 'lent', amount: 5 });
ok((function () { var c = JSON.parse(JSON.stringify(s)); return Core.addDebt(c, { person: 'Zaid', direction: 'lent', amount: 5 }); })(), 'no limit: 4th open debt');
throwsCode(function () { Core.addDebt(fresh(), { person: 'Zaid', direction: 'sideways', amount: 5 }); }, 'err_debt', 'bad direction');
Core.payDebt(s, ah.id, 20, '2026-11-15');
eq(Core.debtOutstanding(s, ah.id), 30, 'partial payment');
throwsCode(function () { Core.payDebt(s, ah.id, 30.001); }, 'err_overpay', 'overpay rejected');
var sum = Core.debtsSummary(s, '2026-12-08');
eq([sum.owedToMe, sum.iOwe], [35, 20], 'debtsSummary totals');
eq(sum.overdue.map(function (o) { return [o.person, o.daysOverdue]; }), [['Ahmad', 37]], 'overdue list');
Core.payDebt(s, ah.id, 30, '2026-12-08');
ok(ah.closed, 'auto-close at 0');
throwsCode(function () { Core.payDebt(s, ah.id, 1); }, 'err_overpay', 'paying a closed debt');
eq(Core.walletBalance(s, 'w_cash'), 0, 'lent 50 from cash, received 50 back');
var wa = Core.whatsAppReminder(s, kh.id, 'en');
ok(wa.indexOf('https://wa.me/?text=') === 0 && decodeURIComponent(wa.split('text=')[1]).indexOf('20.000 JOD') >= 0, 'WhatsApp EN link w/o phone, amount');
var ah2 = Core.addDebt(s, { person: 'أحمد', phone: '079 123 4567', direction: 'lent', amount: 50, dueDate: '2026-11-01' });
var wa2 = Core.whatsAppReminder(s, ah2.id, 'ar');
ok(wa2.indexOf('https://wa.me/962791234567?text=') === 0, 'WhatsApp phone normalised to 962');
var txt = decodeURIComponent(wa2.split('text=')[1]);
ok(txt.indexOf('50.000 دينار') >= 0 && txt.indexOf('2026-11-01') >= 0 && /تذكير/.test(txt), 'WhatsApp AR text has amount and due date');
eq(Core.deleteDebt(s, ah2.id), true, 'deleteDebt');

// ------------------------------------------------------------------ assets
group('assets');
s = fresh();
ok((function () { var c = JSON.parse(JSON.stringify(s)); return Core.addAsset(c, { kind: 'property', name: 'Flat', value: 1000 }); })(), 'no limit: assets for everyone');
Core.setGoldPrices(s, { 24: 93.5, 21: '81.800', 18: 70.1 }, '2026-12-08');
eq([s.settings.goldPrices[21], s.settings.goldPricesUpdated], [81.8, '2026-12-08'], 'setGoldPrices');
var gold = Core.addAsset(s, { kind: 'gold', name: 'Wedding gold', grams: '30', karat: 21 });
eq(Core.assetValue(s, gold), 2454, 'gold = 30g × 81.8');
var flat = Core.addAsset(s, { kind: 'property', name: 'Apartment', value: 60000 });
eq(Core.assetValue(s, flat.id), 60000, 'property = value');
throwsCode(function () { Core.addAsset(s, { kind: 'gold', name: 'x', grams: 5, karat: 22 }); }, 'err_asset', 'bad karat');
throwsCode(function () { Core.addAsset(s, { kind: 'boat', name: 'x', value: 5 }); }, 'err_asset', 'bad kind');
Core.updateAsset(s, gold.id, { grams: 31.5 });
eq(Core.assetValue(s, gold), 2576.7, 'updateAsset grams');
Core.setGoldPrices(s, { 21: 90 });
eq(Core.assetValue(s, gold), 2835, 'gold revalued with new price');
eq(Core.deleteAsset(s, flat.id), true, 'deleteAsset');

// ------------------------------------------------------------------ net worth & briefing
group('netWorth');
s = fresh();
Core.updateWallet(s, 'w_bank', { openingBalance: 1000 });
Core.setGoldPrices(s, { 21: 80 }, '2026-12-01');
Core.addAsset(s, { kind: 'gold', name: 'g', grams: 10, karat: 21 });
var gg = Core.addGoal(s, { name: 'G', target: 500 });
Core.contribute(s, gg.id, 100, '2026-12-01', 'w_bank');
Core.addDebt(s, { person: 'A', direction: 'lent', amount: 50, walletId: 'w_bank', date: '2026-12-01' });
Core.addDebt(s, { person: 'B', direction: 'borrowed', amount: 30, date: '2026-12-01' });
var ln = Core.addInstallmentLoan(s, { name: 'Car', monthlyPayment: 100, totalMonths: 10, startDate: '2026-12-20', walletId: 'w_bank' }, '2026-12-01');
nw = Core.netWorth(s, '2026-12-08');
eq(nw, { wallets: 850, assets: 800, goals: 100, receivables: 50, payables: 30, loans: 1000, total: 770 }, 'netWorth breakdown');

group('todayBriefing');
s = fresh();
Core.setBudget(s, 'cat_food', 100);
Core.addTx(s, { type: 'expense', amount: 95, catId: 'cat_food', date: '2026-12-03' });
Core.addRecurring(s, { type: 'expense', amount: 250, catId: 'cat_rent', freq: 'monthly', day: 11, note: 'Rent' }, '2026-12-01');
Core.addRecurring(s, { type: 'expense', amount: 25, catId: 'cat_bills', freq: 'monthly', day: 9 }, '2026-12-01');
Core.addDebt(s, { person: 'Ahmad', direction: 'lent', amount: 50, date: '2026-11-01', dueDate: '2026-12-01' });
var bg = Core.addGoal(s, { name: 'Laptop', target: 600, deadline: '2027-02-08' });
bg.created = new Date(2026, 9, 8, 12).toISOString();
var br = Core.todayBriefing(s, '2026-12-08', 'en');
ok(br.length <= 5, 'briefing max 5 items');
ok(br.some(function (b) { return b.kind === 'safe'; }), 'briefing always has safe-to-spend');
var rank = { high: 0, med: 1, low: 2 };
ok(br.every(function (b, k) { return k === 0 || rank[br[k - 1].severity] <= rank[b.severity]; }), 'sorted by severity');
var bill = br.filter(function (b) { return b.kind === 'bill' && b.params.name === 'Rent'; })[0];
ok(bill && bill.params.days === 3 && bill.titleKey === 'brief_bill_soon' && bill.params.amount === 250, 'Rent 250 in 3 days');
var tom = br.filter(function (b) { return b.titleKey === 'brief_bill_tomorrow'; })[0];
ok(tom && tom.severity === 'high', 'bill tomorrow is high');
ok(br.some(function (b) { return b.titleKey === 'brief_debt_lent_overdue' && b.severity === 'high'; }), 'overdue debt');
eq(br[0].severity, 'high', 'most urgent first');
ok(br.every(function (b) { return Core.BRIEFING_KEYS.indexOf(b.titleKey) >= 0; }), 'titleKeys are documented keys');

// ------------------------------------------------------------------ free (W50: no Pro tier at all)
group('free');
eq(Core.fnv1a('a'), 0xe40c292c, 'FNV-1a 32-bit reference vector');
eq(['isPro', 'activatePro', 'validateProCode', 'makeProCode', 'proCheck', 'limits'].filter(function (k) { return k in Core; }), [], 'no Pro / limit API');
eq(Core.ERROR_CODES.filter(function (c) { return /pro/.test(c); }), [], 'no Pro error codes');
ok(!('proCode' in fresh().settings), 'default state has no proCode');
// every feature works without any entitlement, well past the old free-plan counts
s = fresh();
for (i = 0; i < 12; i++) {
  Core.addWallet(s, { name: 'W' + i, kind: 'ewallet' });
  Core.addMember(s, 'Member ' + i);
  Core.addRecurring(s, { type: 'expense', amount: 1, catId: 'cat_bills', freq: 'monthly', day: 1 }, '2026-12-01');
  Core.addGoal(s, { name: 'Goal ' + i, target: 100, autoMonthly: 5 }, '2026-12-01');
  Core.addDebt(s, { person: 'P' + i, direction: 'lent', amount: 5 });
  Core.addAsset(s, { kind: 'property', name: 'A' + i, value: 10 });
  Core.addInstallmentLoan(s, { name: 'L' + i, monthlyPayment: 10, totalMonths: 3, startDate: '2026-12-05' }, '2026-12-01');
}
eq([s.wallets.length, s.settings.members.length, s.goals.length, s.debts.length, s.assets.length, s.loans.length, s.recurring.length],
  [14, 13, 12, 12, 12, 12, 36], 'wallets, members, goals, debts, assets, loans and recurring all unlimited');
var wl = s.wallets[2]; Core.archiveWallet(s, wl.id); Core.archiveWallet(s, wl.id, false);
ok(!wl.archived, 'unarchive wallet without entitlement');
Core.updateGoal(s, s.goals[0].id, { archived: true }, '2026-12-01'); Core.updateGoal(s, s.goals[0].id, { archived: false }, '2026-12-01');
ok(!s.goals[0].archived, 'unarchive goal without entitlement');
Core.updateRecurring(s, s.recurring[0].id, { active: false }); Core.updateRecurring(s, s.recurring[0].id, { active: true });
ok(s.recurring[0].active, 'reactivate recurring without entitlement');
ok(Core.toCSV(s).length > 0 && Core.exportJSON(s).length > 0, 'CSV and JSON export without entitlement');
// an old Pro document (valid legacy code + other legacy entitlement keys) still loads / imports; the fields are dropped
var oldPro = JSON.parse(JSON.stringify(v1)); oldPro.version = 2;
oldPro.settings.proCode = 'WAFRA-AB12-' + Core.fnv1a('AB12wafra-salt-2026').toString(36).toUpperCase().padStart(4, '0').slice(0, 4);
oldPro.settings.proUntil = '2099-01-01'; oldPro.entitlement = 'pro';
var mo = Core.migrate(JSON.parse(JSON.stringify(oldPro)));
ok(!('proCode' in mo.settings) && !('proUntil' in mo.settings) && !('entitlement' in mo), 'migrate drops legacy Pro fields');
eq([mo.tx.length, mo.recurring.length, Core.getCategory(mo, 'cat_food').budget], [1, 1, 100], 'old Pro document data kept');
var io = fresh('en');
Core.importJSON(io, { app: 'wafra', version: 2, exported: '2026-11-30T10:00:00.000Z', state: oldPro });
eq([io.tx.length, io.recurring.length, 'proCode' in io.settings], [1, 1, false], 'old Pro backup imports; no Pro code adopted');

// ------------------------------------------------------------------ backup / import / household
group('export/import');
var src = fresh('en'); Core.loadDemo(src, '2026-12-08');
var backup = Core.exportJSON(src);
var parsed = JSON.parse(backup);
eq([parsed.app, parsed.version], ['wafra', 2], 'backup envelope');
var dst = fresh('en');
var res = Core.importJSON(dst, backup);
ok(res.added > 0, 'import adds records');
var countsAfter1 = snap([dst.tx.length, dst.goals.length, dst.goalTx.length, dst.recurring.length, dst.debts.length, dst.assets.length, dst.loans.length]);
Core.importJSON(dst, backup);
eq(snap([dst.tx.length, dst.goals.length, dst.goalTx.length, dst.recurring.length, dst.debts.length, dst.assets.length, dst.loans.length]), countsAfter1, 'importing twice never duplicates');
eq(Core.netWorth(dst, '2026-12-08'), Core.netWorth(src, '2026-12-08'), 'restored device: identical net worth breakdown');
ok(src.wallets.every(function (w) { return Core.walletBalance(dst, w.id) === Core.walletBalance(src, w.id); }), 'restored device: identical wallet balances');
eq(dst.goals.map(function (g) { return Core.goalProgress(dst, g.id, '2026-12-08').saved; }), src.goals.map(function (g) { return Core.goalProgress(src, g.id, '2026-12-08').saved; }), 'restored goals identical');
eq(Core.postDueRecurring(dst, '2026-12-08').length, 0, 'restored recurring does not re-post');

group('import validation (all-or-nothing)');
var target = fresh('en'); Core.addTx(target, { type: 'expense', amount: 3, catId: 'cat_food', date: '2026-12-01' });
var before = snap(target);
var dmg = JSON.parse(backup); dmg.state.tx[dmg.state.tx.length - 1].amount = 'abc';
throwsCode(function () { Core.importJSON(target, JSON.stringify(dmg)); }, 'err_backup', 'one bad record → err_backup');
eq(snap(target), before, 'state untouched after damaged import');
var dmg2 = JSON.parse(backup); dmg2.state.tx[0].catId = 'cat_missing';
throwsCode(function () { Core.importJSON(target, dmg2); }, 'err_backup', 'dangling category reference rejected');
var dmg3 = JSON.parse(backup); dmg3.state.debts = 'oops';
throwsCode(function () { Core.mergeHousehold(target, dmg3); }, 'err_backup', 'mergeHousehold validates shape');
throwsCode(function () { Core.importJSON(target, '{not json'); }, 'err_backup', 'malformed JSON');
throwsCode(function () { Core.importJSON(target, { app: 'other', version: 2, state: {} }); }, 'err_backup', 'wrong app');
throwsCode(function () { Core.importJSON(target, { app: 'wafra', version: 9, state: {} }); }, 'err_backup', 'future version');
eq(snap(target), before, 'state untouched after every rejected import');
var usd = fresh('en'); usd.settings.currency = 'USD'; Core.addTx(usd, { type: 'expense', amount: 1, catId: 'cat_food', date: '2026-12-01' });
throwsCode(function () { Core.importJSON(usd, backup); }, 'err_currency', 'currency mismatch rejected');

group('envelope v3 (.NET export, W56)');
var net = JSON.parse(Core.exportJSON(src)); net.version = 3; net.hashSchema = 2;   // what the .NET app writes
var rv = fresh('en'); Core.importJSON(rv, JSON.stringify(net));
ok(src.wallets.every(function (w) { return Core.walletBalance(rv, w.id) === Core.walletBalance(src, w.id); }), 'restore accepts a .NET envelope v3 backup');
var hv = fresh('en'), hvBefore = snap(hv);
throwsCode(function () { Core.mergeHousehold(hv, JSON.stringify(net)); }, 'err_merge_version', 'household merge refuses a .NET (hashSchema) file');
var net2 = JSON.parse(JSON.stringify(net)); net2.version = 2;
throwsCode(function () { Core.mergeHousehold(hv, net2); }, 'err_merge_version', 'household merge refuses any file carrying a hashSchema');
eq(snap(hv), hvBefore, 'refused household merge leaves state untouched');
var fut = JSON.parse(JSON.stringify(net)); fut.version = 4;
throwsCode(function () { Core.importJSON(fresh('en'), fut); }, 'err_backup', 'future envelope (4) still rejected');
ok(Core.ERROR_CODES.indexOf('err_merge_version') >= 0, 'err_merge_version is a documented error code');

group('native .NET export with tombstones (W59)');
// Generated by the .NET WafraService.ExportJson (tests/Wafra.Core.Tests/Review12Tests.cs regenerates and compares it).
var NATIVE = fs.readFileSync(path.join(__dirname, 'Wafra.Core.Tests', 'Fixtures', 'native-export-tombstones.json'), 'utf8');
var NATIVE_CASH = -3.25, NATIVE_BANK = 620;   // = Review12Tests.CashBalance / BankBalance (native balances)
var nat = JSON.parse(NATIVE);
ok(nat.version === 3 && nat.state.tx.some(function (t) { return t.id === 'fx_tx_deleted' && t.deleted === true && t.amount === 10; }),
  'fixture is native: envelope 3 with the deleted 10 JOD expense (ChatGPT repro)');
var ne = fresh('en');
var nr = Core.importJSON(ne, NATIVE);
eq([Core.walletBalance(ne, 'w_cash'), Core.walletBalance(ne, 'w_bank')], [NATIVE_CASH, NATIVE_BANK], 'empty destination: native balances (deleted 10 JOD not counted)');
['tx', 'goals', 'goalTx', 'recurring', 'debts', 'assets'].forEach(function (k) {
  ok(nat.state[k].filter(function (x) { return x.deleted; }).every(function (x) { return !ne[k].some(function (y) { return y.id === x.id; }); }), 'no tombstone imported as live: ' + k);
});
ok(ne.tx.every(function (t) { return t.deleted !== true; }), 'no deleted tx row at all');
eq(Core.postDueRecurring(ne, '2027-01-31').length, 0, 'deleted recurring never posts');
// populated destination: it still has the deleted tx live (imported before the deletion) and the deleted goal + contribution,
// plus a local-only coffee
var np = fresh('en');
Core.addTx(np, { type: 'expense', amount: 1.5, catId: 'cat_coffee', date: '2026-12-07', walletId: 'w_cash' });
var older = JSON.parse(NATIVE);
['tx', 'goals', 'goalTx', 'recurring', 'debts', 'assets'].forEach(function (k) { older.state[k].forEach(function (x) { x.deleted = false; }); });
Core.importJSON(np, older);                                          // the state before the deletions
eq(Core.walletBalance(np, 'w_cash'), NATIVE_CASH - 10 - 15 - 1.5, 'populated: before the deletions the 10 JOD expense and the 15 JOD loan to Zaid count');
var pr = Core.importJSON(np, NATIVE);
eq([Core.walletBalance(np, 'w_cash'), Core.walletBalance(np, 'w_bank')], [NATIVE_CASH - 1.5, NATIVE_BANK], 'populated destination: tombstones remove the local copies, local coffee kept');
ok(pr.removed >= 6 && !np.goals.some(function (g) { return g.id === 'fx_goal_laptop'; }) && !np.debts.length && !np.assets.length, 'tombstoned goal/goalTx/recurring/debt/asset removed locally');
var again = JSON.parse(snap(np)), ar = Core.importJSON(again, NATIVE);
eq([ar.added, ar.removed, Core.walletBalance(again, 'w_cash')], [0, 0, NATIVE_CASH - 1.5], 're-import: nothing added or removed, same balance');
// a tombstone for a record still used here refuses the whole file, state untouched
var nc = fresh('en'); Core.importJSON(nc, older);
Core.contribute(nc, 'fx_goal_laptop', 5, '2026-12-07');               // a local contribution the native file doesn't know
var ncBefore = snap(nc);
throwsCode(function () { Core.importJSON(nc, NATIVE); }, 'err_tombstone_conflict', 'deleted goal still used here → refused');
eq(snap(nc), ncBefore, 'refused file leaves state untouched');
// member tombstones; live + deleted for the same id is invalid
var nm = fresh('en'); var zm = Core.addMember(nm, 'Zaid');
var withMember = JSON.parse(NATIVE); withMember.state.settings.members.push({ id: zm.id, name: 'Zaid', deleted: true });
Core.importJSON(nm, withMember);
ok(!nm.settings.members.some(function (m) { return m.id === zm.id; }), 'deleted member removed, never imported live');
var clash = JSON.parse(NATIVE); clash.state.tx.push(Object.assign({}, clash.state.tx[0], { deleted: true }));
throwsCode(function () { Core.importJSON(fresh('en'), clash); }, 'err_backup', 'same id live and deleted → err_backup');
ok(Core.ERROR_CODES.indexOf('err_tombstone_conflict') >= 0, 'err_tombstone_conflict documented');

group('import v1 backup');
var tv = fresh('en');
Core.importJSON(tv, { app: 'wafra', version: 1, exported: '2026-11-30T10:00:00.000Z', state: v1 });
eq([tv.tx.length, tv.tx[0].walletId, tv.recurring[0].kind], [1, 'w_cash', 'tx'], 'v1 backup migrated on import');
eq(Core.getCategory(tv, 'cat_food').budget, 100, 'v1 budget restored');
ok(Core.getCategory(tv, 'cat_coffee'), 'local v2 categories kept');

group('mergeHousehold');
var omarS = fresh('en'), saraS = fresh('en');
var saraMember = Core.addMember(saraS, 'Sara');
Core.setCurrentMember(saraS, saraMember.id);
saraS.settings.proCode = 'WAFRA-SARA-0000'; // a legacy Pro field in the partner's file is ignored
Core.addTx(saraS, { type: 'expense', amount: 12.5, catId: 'cat_groceries', date: '2026-12-05' });
var shared = Core.addRecurring(saraS, { type: 'expense', amount: 250, catId: 'cat_rent', freq: 'monthly', day: 2, remainingCount: 10 }, '2026-10-01');
Core.postDueRecurring(saraS, '2026-12-08');
Core.addTx(omarS, { type: 'expense', amount: 3, catId: 'cat_coffee', date: '2026-12-06' });
var file = Core.exportJSON(saraS);
Core.mergeHousehold(omarS, file);
Core.mergeHousehold(omarS, file);
eq(omarS.tx.length, 5, 'household merge idempotent (1 own + 4 partner tx)');
ok(Core.monthSummary(omarS, '2026-12-08').byMember.some(function (b) { return b.memberId === saraMember.id && b.spent === 262.5; }), 'who paid: partner spending by member');
ok(!('proCode' in omarS.settings), 'household merge never adopts a legacy Pro code');
// omar's device runs further ahead, then an older partner file arrives: recurring must not rewind
Core.postDueRecurring(omarS, '2027-01-03');
var omarRec = omarS.recurring.filter(function (r) { return r.id === shared.id; })[0];
var aheadState = snap([omarRec.nextDate, omarRec.remainingCount]);
Core.mergeHousehold(omarS, file);
eq(snap([omarRec.nextDate, omarRec.remainingCount]), aheadState, 'older recurring copy does not rewind nextDate/remainingCount');
Core.mergeHousehold(saraS, Core.exportJSON(omarS));
eq(saraS.tx.length, omarS.tx.length, 'both partners converge to the same tx set');

// ------------------------------------------------------------------ csv
group('toCSV');
s = fresh('en');
Core.addTx(s, { type: 'expense', amount: 2.5, catId: 'cat_food', date: '2026-12-02', note: 'Falafel, hummus "big"' });
Core.addTx(s, { type: 'income', amount: 650, catId: 'cat_salary', date: '2026-12-01', note: '=cmd()' });
Core.addTx(s, { type: 'expense', amount: 1, catId: 'cat_food', date: '2026-11-30' });
var csv = Core.toCSV(s, '2026-12-01', '2026-12-31').split('\r\n');
eq(csv[0], 'date,type,category,amount,note', 'CSV header');
eq(csv[1], "2026-12-01,income,Salary,650.000,'=cmd()", 'CSV sorted, 3 dp, formula guard');
eq(csv[2], '2026-12-02,expense,Food,2.500,"Falafel, hummus ""big"""', 'CSV escaping');
eq(csv.length, 4, 'CSV date range filter');

// ------------------------------------------------------------------ demo
group('loadDemo');
var demo = fresh('ar');
var TODAY = '2026-12-08';
Core.loadDemo(demo, TODAY);
var demoSnap = snap(demo.tx.map(function (x) { return x.id; }));
Core.loadDemo(demo, TODAY);
eq(snap(demo.tx.map(function (x) { return x.id; })), demoSnap, 'loadDemo twice adds nothing');
eq(demo.settings.members.map(function (m) { return m.name; }), ['عمر', 'سارة'], 'demo couple Omar & Sara (Arabic)');
eq(demo.wallets.map(function (w) { return w.kind; }).sort(), ['bank', 'cash', 'ewallet'], 'Cash, Arab Bank, CliQ');
ok(demo.tx.every(function (x) { return x.date <= TODAY && x.date >= '2026-10-01'; }), 'demo tx from Oct 1 (2 months back) to today');
eq(demo.tx.filter(function (x) { return x.catId === 'cat_salary'; }).length, 6, 'two salaries per month × 3 months');
ok(demo.tx.some(function (x) { return x.catId === 'cat_rent' && x.amount === 250; }), 'rent 250');
ok(demo.tx.some(function (x) { return x.catId === 'cat_fastfood'; }) && demo.tx.some(function (x) { return x.catId === 'cat_coffee'; }), 'fast food + coffee dailies');
var carLoan = demo.loans[0];
eq([carLoan.monthlyPayment, carLoan.totalMonths], [180, 48], 'car loan 180 × 48');
ok(Core.loanRemaining(demo, carLoan.id) > 0 && Core.loanRemaining(demo, carLoan.id) < 180 * 48, 'car loan partly paid');
var dsum = Core.debtsSummary(demo, TODAY);
eq([dsum.owedToMe, dsum.iOwe, dsum.overdue.length], [50, 20, 1], 'Ahmad owes 50 (overdue), I owe Khaled 20');
var goldA = demo.assets.filter(function (a) { return a.kind === 'gold'; })[0];
eq([goldA.grams, goldA.karat], [30, 21], 'gold 30g 21k');
eq(Core.assetValue(demo, demo.assets.filter(function (a) { return a.kind === 'property'; })[0]), 60000, 'apartment 60,000');
var laptop = demo.goals.filter(function (g) { return g.target === 600; })[0];
eq(Core.goalProgress(demo, laptop.id, TODAY).status, 'behind', 'Laptop 600 is behind');
var emerg = demo.goals.filter(function (g) { return g.autoMonthly === 50; })[0];
ok(emerg && Core.goalSaved(demo, emerg.id) >= 100, 'Emergency fund with autoMonthly 50 auto-saved');
ok(demo.goals.length === 3, 'Laptop, Hajj/Umrah, Emergency');
ok(demo.wallets.every(function (w) { return Core.walletBalance(demo, w.id) >= 0; }), 'demo wallet balances are non-negative');
// net worth reconciliation, independently recomputed from raw rows in minor units
var C = 'JOD', mm = function (x) { return Core.toMinor(x, C); };
var walletsM = 0;
demo.wallets.forEach(function (w) { walletsM += mm(w.openingBalance); });
demo.tx.forEach(function (x) { if (x.type === 'income') walletsM += mm(x.amount); else if (x.type === 'expense') walletsM -= mm(x.amount); });
demo.goalTx.forEach(function (x) { if (x.walletId) walletsM -= mm(x.amount); });
demo.debts.forEach(function (d) { if (d.walletId) walletsM += d.direction === 'lent' ? -mm(d.amount) : mm(d.amount); });
var dnw = Core.netWorth(demo, TODAY);
eq(Core.toMinor(dnw.wallets, C), walletsM, 'netWorth.wallets = Σopening + income − expense − goal deposits ± debts (transfers net to 0)');
var walletSum = 0; demo.wallets.forEach(function (w) { walletSum += mm(Core.walletBalance(demo, w.id, TODAY)); });
eq(Core.toMinor(dnw.wallets, C), walletSum, 'netWorth.wallets = Σ walletBalance');
eq(Core.toMinor(dnw.total, C), mm(dnw.wallets) + mm(dnw.assets) + mm(dnw.goals) + mm(dnw.receivables) - mm(dnw.payables) - mm(dnw.loans), 'netWorth.total reconciles');
eq(dnw.assets, Core.round(30 * demo.settings.goldPrices[21] + 60000, C), 'netWorth.assets = gold + apartment');
eq([dnw.receivables, dnw.payables], [50, 20], 'netWorth receivables/payables');
var dbr = Core.todayBriefing(demo, TODAY, 'ar');
// 'posted' depends on the wall clock (tx.created vs the fixed TODAY), so it's excluded to keep the test date-independent.
ok(dbr.filter(function (b) { return b.kind !== 'posted'; }).length === 4 && dbr.some(function (b) { return b.kind === 'debt'; }), 'demo briefing has 4 non-posted items incl. Ahmad');
var dms = Core.monthSummary(demo, '2026-11-15');
ok(dms.daily.spent > 0 && dms.monthly.spent >= 250 + 180 + 25 && dms.byMember.length === 2, 'demo month: daily/monthly split and both members');
ok(dms.income === 1130, 'demo month income 650 + 480');
ok(!dbr.some(function (b) { return b.kind === 'budget' && Core.getCategory(demo, b.params.catId).kind === 'monthly' && b.params.pct <= 100; }), 'fixed monthly bills at 100% are not budget alerts');

// ------------------------------------------------------------------ done
console.log((failed ? 'FAILED' : 'OK') + ': ' + passed + ' passed, ' + failed + ' failed');
if (failed) process.exitCode = 1;
