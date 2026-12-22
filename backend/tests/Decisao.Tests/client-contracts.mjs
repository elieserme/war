// Run each client's HTTP and session modules against the disposable Kestrel host.
// Only the bundler configuration and browser / Expo storage are substituted.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { registerHooks, stripTypeScriptTypes } from 'node:module';

const [base, email] = process.argv.slice(2);
assert.ok(['127.0.0.1', 'localhost', '[::1]'].includes(new URL(base).hostname));
const root = new URL('../../../', import.meta.url);
const storage = new Map();
globalThis.BroadcastChannel = undefined; // Single tab. No channel should keep Node running.
// Use in-memory browser storage so the test cannot read or persist an operator session.
globalThis.localStorage = globalThis.sessionStorage = {
  getItem: k => storage.get(k) ?? null,
  setItem: (k, v) => storage.set(k, v),
  removeItem: k => storage.delete(k)
};
registerHooks({
  // Redirect Expo dependencies and frontend aliases to the isolated Node fixture.
  resolve(name, context, next) {
    if (name === 'expo-secure-store' || name === '../config')
      return {url: 'fixture:' + name, shortCircuit: true};
    if (name === '@/auth/session') name = '../auth/session';
    if (context.parentURL?.endsWith('.ts') && name.startsWith('.')) name += '.ts';
    return next(name, context);
  },
  // Load real client TypeScript against loopback, replacing only platform-specific dependencies.
  load(url, context, next) {
    const module = source => ({source, format: 'module', shortCircuit: true});
    if (url === 'fixture:../config') return module('export const API_URL = ' + JSON.stringify(base));
    if (url === 'fixture:expo-secure-store') return module(
      'export const getItemAsync = localStorage.getItem, setItemAsync = localStorage.setItem, deleteItemAsync = localStorage.removeItem');
    if (!url.endsWith('.ts')) return next(url, context);
    const source = readFileSync(new URL(url), 'utf8').replaceAll('import.meta.env.VITE_API_URL', JSON.stringify(base));
    return module(stripTypeScriptTypes(source, {mode: 'transform'}));
  }
});

if (process.argv[4] === 'nfce') {
  await import('./mobile-fiscal.mjs');
} else for (const name of ['frontend', 'mobile']) {
  const {api} = await import(new URL(name + '/src/api/client.ts', root));
  const session = await import(new URL(name + '/src/auth/session.ts', root));
  const auth = await api.post('/auth/signin', {email, password: process.env.TEST_ACCOUNT_PASSWORD}, {auth: false});
  await session.saveSession(auth, true);
  const renewed = name === 'frontend' ? await session.refreshSession(base) : await session.refreshSession();
  assert.ok(renewed && renewed.refreshToken !== auth.refreshToken);
  const me = await api.get('/auth/me');
  assert.ok(me.stores.length > 0);
  assert.deepEqual(auth.stores, me.stores);
  assert.deepEqual(renewed.stores, me.stores);
  assert.equal(me.user.email, email);
  const item = await api.get("/products/lookup", {code: "PDV"});
  assert.equal(item.salePrice, "14.90");
  const accounts = await api.get('/financial-accounts');
  assert.equal(accounts.find(x => x.kind === 'cash').currentBalance, '12.30');
  const balances = await api.get('/stock/balances', {productId: [item.id], storeId: me.stores[0], size: 200});
  assert.equal(balances[0].available, '12.0000');
  assert.equal(balances[0].averageCost, '3.5000');
  const feed = await api.get("/sync/changes", {profile: name === "mobile" ? "mobile" : "desktop"});
  assert.ok(feed.changes.some(row => row.entity === "stock_balance" && row.data.available === '12.0000'));
  assert.ok(feed.changes.some(row => row.entity === "product" && row.data.sku === "PDV"));
  assert.equal((await api.get("/sync/changes", {profile: name === "mobile" ? "mobile" : "desktop", since: feed.cursor})).changes.length, 0);
  if (name === 'frontend') {
    const board = await api.get('/service-orders/board');
    assert.equal(board.find(x => x.status === 'open').orders[0].code, 'OS-000001');
    const title = await api.post('/financial-titles', {kind: 'receivable', description: 'Teste', totalAmount: '25.00'});
    assert.equal(title.installments[0].remaining, '25.00');
    const account = await api.post('/financial-accounts', {name: 'Conta', kind: 'checking', storeId: me.stores[0]});
    const method = await api.post('/payment-methods', {name: 'Pix', kind: 'pix', financialAccountId: account.id});
    const sale = await api.post('/sales-orders/calculate', {channel: 'counter', storeId: me.stores[0],
      items: [{productId: item.id, quantity: '1', unitPrice: '14.90'}]});
    assert.equal(sale.total, '14.90');
    const term = await api.post('/payment-terms', {name: '30 dias', installments: [{days: 30, percent: 100}]});
    const conditions = {paymentTermId: term.id, deliveryDate: '2099-12-31'};
    const draft = await api.post('/sales-orders', {storeId: sale.storeId, warehouseId: sale.warehouseId, conditions,
      items: [{productId: item.id, quantity: '1', unitPrice: '14.90', discountAmount: '0.50'}]});
    const line = draft.items[0];
    const draftPath = '/sales-orders/' + draft.id;
    assert.equal(await api.put(draftPath, {storeId: draft.storeId, warehouseId: draft.warehouseId,
      issueDate: draft.issueDate, items: [{id: line.id, productId: line.productId, variantId: line.variantId,
        packageId: line.packageId, quantity: '2', unitPrice: line.unitPrice, discountAmount: line.discountAmount}]}), undefined);
    const updated = await api.get(draftPath);
    assert.equal(updated.total, '29.30');
    assert.deepEqual(updated.conditions, conditions);
    const edit = {storeId: draft.storeId, warehouseId: draft.warehouseId, issueDate: draft.issueDate,
      items: [{id: line.id, productId: item.id, quantity: '2', unitPrice: line.unitPrice}]};
    await assert.rejects(api.put(draftPath, {...edit, conditions: {...conditions, deliveryDate: '2000-01-01'}}),
      error => error.status === 422);
    assert.deepEqual((await api.get(draftPath)).conditions, conditions);
    await api.put(draftPath, {...edit, conditions: {paymentTermId: null, deliveryDate: null}});
    assert.equal((await api.get(draftPath)).conditions.paymentTermId ?? null, null);
    assert.equal((await api.get(draftPath)).conditions.deliveryDate ?? null, null);
    for (const key of ['id', 'variantId', 'packageId', 'discountAmount']) {
      assert.ok(line[key]);
      assert.equal(updated.items[0][key], line[key]);
    }
    const companyBank = await api.post('/financial-accounts', {name: 'Empresa', kind: 'checking'});
    const settlementMethod = await api.post('/payment-methods', {name: 'Pix empresa', kind: 'pix', financialAccountId: companyBank.id});
    const batch = {id: '01990be2-3260-77b4-805a-144d9ffe7390', accountId: companyBank.id, paymentMethodId: settlementMethod.id,
      items: [{installmentId: title.installments[0].id, amount: '10.00', expectedRemaining: '25.00'}]};
    await assert.rejects(api.post('/financial-installments/settle-batch', {...batch, paymentMethodId: method.id}),
      error => error.status === 422 && !!error.problem.errors.paymentMethodId);
    await assert.rejects(api.post('/financial-installments/settle-batch', {...batch, accountId: account.id, paymentMethodId: method.id}),
      error => error.status === 422 && !!error.problem.errors.accountId);
    await api.post('/financial-installments/settle-batch', batch);
    await api.post('/financial-installments/settle-batch', batch);
    const statementPath = '/financial-accounts/' + companyBank.id + '/statement';
    const paid = await api.get(statementPath);
    assert.equal(paid.closingBalance, '10.00');
    const parts = '/financial-installments';
    assert.equal((await api.get(parts, {titleId: title.id, status: ['open', 'partial']}))[0].remaining, '15.00');
    assert.equal((await api.get(parts, {titleId: title.id, status: 'open'})).length, 0);
    await assert.rejects(api.get(parts, {status: 'invalid'}), error => error.status === 400);
    assert.equal(paid.transactions[0].paymentMethodId, settlementMethod.id);
    const original = paid.transactions[0].id;
    const reversal = {id: '01990be2-3260-77b4-805a-144d9ffe7391'};
    const undo = '/financial-transactions/' + original + '/reverse';
    assert.equal((await api.post(undo, reversal)).id, (await api.post(undo, reversal)).id);
    const reversed = await api.get(statementPath);
    assert.deepEqual(reversed.reversedTransactionIds, [original]);
    assert.equal(reversed.transactions.find(row => row.reversalOf === original).paymentMethodName, 'Pix empresa');
    assert.equal(reversed.closingBalance, '0.00');
    const supplier = await api.post('/partners', {name: 'Fornecedor', personType: 'company', isSupplier: true});
    const order = await api.post('/purchase-orders', {supplierId: supplier.id, storeId: me.stores[0],
      items: [{productId: item.id, quantity: '2.0000', unitCost: '4.2200'}]});
    assert.equal(order.total, '8.44');
    assert.equal(method.kind, 'pix');
    const page = await api.page('/roles', {page: 0, size: 2});
    assert.equal(page.total, 7);
    assert.equal(page.rows.length, 2);
    assert.ok((await api.get('/permissions')).some(m => m.module === 'users'));
  } else {
    assert.ok(feed.changes.some(row => row.entity === 'payment_method' && row.data.kind === 'pix'));
    const order = {id: '01990be2-3260-77b4-805a-144d9ffe7366', channel: 'mobile', storeId: me.stores[0],
      complete: true, offlineAt: new Date().toISOString(), discountPercent: '0',
      items: [{productId: item.id, quantity: '1', unitPrice: '14.90', discountPercent: '0'}],
      payments: [{paymentMethodId: feed.changes.find(row => row.entity === 'payment_method' && row.data.kind === 'pix').id,
        amount: '14.90', installments: 1, receivedAmount: null}]};
    assert.equal((await api.post('/sales-orders', order)).status, 'completed');
    assert.equal((await api.post('/sales-orders', order)).id, order.id);
    const job = feed.changes.find(row => row.entity === 'service_order').data;
    const {offerSchedule, applySchedule} = await import(new URL('mobile/src/api/payment-plan.ts', root));
    const term = await api.post('/payment-terms', {name: 'Entrada e saldo', installments: [
      {days: 15, percent: 25}, {days: 45, percent: 75}]});
    const credit = await api.post('/payment-methods', {name: 'Crediário', kind: 'store_credit',
      generatesReceivable: true, maxInstallments: 2});
    const mixed = {channel: 'mobile', storeId: order.storeId, customerId: job.customerId, items: order.items,
      conditions: {paymentTermId: term.id, deliveryDate: null}};
    const proposal = await api.post('/sales-orders/calculate', mixed);
    const schedule = offerSchedule(proposal, '10.02', 2);
    assert.deepEqual(schedule.map(p => p.amount), ['2.51', '7.51']);
    const requestMixed = {...mixed, id: '01990be2-3260-77b4-805a-144d9ffe7392', complete: true,
      payments: applySchedule([{...order.payments[0], amount: '4.88'},
        {paymentMethodId: credit.id, amount: '10.02', installments: 1}], 1, schedule)};
    const saved = await api.post('/sales-orders', requestMixed);
    assert.equal(saved.scheduleApplied, true);
    assert.deepEqual(saved.schedule, schedule);
    assert.equal((await api.post('/sales-orders', requestMixed)).id, saved.id);
    const dues = await api.get('/financial-installments', {sourceId: saved.id});
    assert.equal(dues.length, 3);
    assert.deepEqual(dues.map(p => p.paidAmount), ['4.88', '0.00', '0.00']);
    assert.deepEqual(dues.map(p => p.remaining), ['0.00', '2.51', '7.51']);
    const queued = {...requestMixed, id: '01990be2-3260-77b4-805a-144d9ffe7393',
      provisionalCode: 'M014-000031', offlineAt: proposal.issueDate + 'T03:00:00.000Z'};
    const replay = await api.post('/sales-orders', queued);
    assert.deepEqual(replay.schedule, schedule);
    assert.equal((await api.post('/sales-orders', queued)).id, queued.id);
    const open = await api.get('/financial-installments', {sourceId: queued.id, status: 'open'});
    assert.deepEqual(open.map(p => p.remaining), ['2.51', '7.51']);
    const ticket = {id: '01990be2-3260-77b4-805a-144d9ffe7367', customerId: job.customerId, storeId: me.stores[0],
      priority: 'normal', serviceLocation: 'in_store', reportedIssue: 'Bateria', items: [], equipments: [],
      offlineAt: new Date().toISOString(), answers: []};
    assert.equal((await api.post('/service-orders', ticket)).code, 'OS-000002');
    assert.equal((await api.post('/service-orders', ticket)).id, ticket.id);
    const sessions = await api.get('/auth/sessions');
    assert.ok(sessions[0].current);
    await api.delete('/auth/sessions/' + sessions[1].familyId);

    // Return the mobile sale from the web and replay a lost response.
    const { api: web } = await import(new URL('frontend/src/api/client.ts', root));
    const webSession = await import(new URL('frontend/src/auth/session.ts', root));
    const { quoteReturn } = await import(new URL('frontend/src/api/sale-returns.ts', root));
    await webSession.saveSession(await web.post('/auth/signin',
      {email, password: process.env.TEST_ACCOUNT_PASSWORD}, {auth: false}), false);
    const bank = await web.post('/financial-accounts', {name: 'Caixa teste', kind: 'cash',
      storeId: me.stores[0], openingBalance: '50.00'});
    const shift = await web.post('/cash-sessions/open', {storeId: me.stores[0],
      financialAccountId: bank.id, openingAmount: '50.00'});
    const detail = await web.get('/sales-orders/' + order.id);
    const quote = quoteReturn(detail.items, {[detail.items[0].id]: '1'});
    const path = '/sales-orders/' + order.id + '/returns';
    const request = {id: '01990be2-3260-77b4-805a-144d9ffe7389', reason: 'Troca',
      expectedReturnedAmount: detail.returnedAmount, ...quote};
    const receipt = await web.post(path, request);
    assert.equal(receipt.amount, '14.90');
    assert.equal((await web.post(path, request)).id, receipt.id);
    assert.equal((await web.get(path)).length, 1);
    const page = await web.page('/financial-transactions',
      {cashSessionId: shift.id, kind: 'sale_return', size: 100, page: 0});
    assert.equal(page.total, 1);
    assert.equal(page.rows[0].cashSessionId, shift.id);
    assert.equal(page.rows[0].saleId, order.id);
    assert.equal((await web.get('/cash-sessions/' + shift.id + '/summary')).expected, '35.10');
    await webSession.clearSession();
  }
  await api.post('/auth/signout', {refreshToken: renewed.refreshToken});
  await session.clearSession();

  // A pending invitation survives registration in another company. Never print the link.
  const guest = process.env.TEST_GUEST_DOCUMENT;
  const invitation = '/auth/invitations/' + process.env.TEST_INVITATION;
  const preview = await api.get(invitation, undefined, {auth: false});
  assert.equal(preview.hasAccount, name === 'mobile');
  assert.equal(preview.email, guest + '@example.invalid');
  const password = process.env.TEST_ACCOUNT_PASSWORD;
  if (name === 'frontend') {
    const registered = await api.post('/auth/signup', {
      company: {cnpj: guest, legalName: 'Demo', tradeName: 'Demo', taxRegime: 'simples_nacional',
        address: {zipCode: '00000000', city: 'Teste', state: 'SP'}},
      user: {name: 'Demo', email: preview.email, password, acceptTerms: true},
    }, {auth: false});
    await session.saveSession(registered, false);
    const status = await api.get('/auth/mfa');
    assert.deepEqual(status, {enabled: false, enabledAt: null, recoveryCodesLeft: 0});
    const setup = await api.post('/auth/mfa/setup', {});
    assert.ok(setup.secret && setup.otpauthUrl.startsWith('otpauth://'));
    await api.post('/auth/signout', {refreshToken: registered.refreshToken});
    await session.clearSession();
  } else {
    const joined = await api.post(invitation + '/accept', {password}, {auth: false});
    assert.deepEqual(joined.roles, ['seller']);
    assert.equal(joined.company.id, me.company.id);
    assert.equal(joined.companies.length, 2);
  }
}
