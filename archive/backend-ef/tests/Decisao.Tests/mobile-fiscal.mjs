// Loaded by client-contracts.mjs with loopback Kestrel and the Expo storage shim.
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {api, NetworkError, rawRequest} from '../../../mobile/src/api/client.ts';
import {saveSession} from '../../../mobile/src/auth/session.ts';
import {migrate} from '../../../mobile/src/db/schema.ts';
import {memoryDb} from '../../../mobile/src/db/testing.ts';
import {openCertificate} from '../../../mobile/src/shared/certificate.ts';
import {keepCertificate} from '../../../mobile/src/sync/contingency.ts';
import {SyncEngine} from '../../../mobile/src/sync/engine.ts';
import {apiHttp} from '../../../mobile/src/sync/http.ts';
import {keptNfce} from '../../../mobile/src/sync/nfce.ts';
import {issueDay, localSchedule, localTerms} from '../../../mobile/src/sync/paymentPlan.ts';
import {recordSale} from '../../../mobile/src/sync/sale.ts';
import {prepare, signedPrint, hasUnsent} from '../../../mobile/src/sync/signed.ts';
import {uuid7} from '../../../mobile/src/sync/uuid7.ts';

globalThis.require = createRequire(import.meta.url);
const {storeId, productId, paymentMethodId, pix, debit, credit, pfx, password, cnpj, address, login} = JSON.parse(readFileSync(0, 'utf8'));
await saveSession(await api.post('/auth/signin', {email: process.argv[3], password: login}, {auth: false}), true);
const sellerId = (await api.get('/auth/me')).user.id;
const base = '/fiscal/establishments/' + storeId;
const db = memoryDb();
try {
  await migrate(db);
  const engine = new SyncEngine({db, http: apiHttp, platform: 'android'});
  const deviceNumber = await engine.register(0);
  const customer = await api.post('/partners', {name: 'Teste', personType: 'individual'});
  const cases = [];
  for (const [kind, code, installments] of [
    ['store_credit', '05', [{days: 15, percent: 25}, {days: 45, percent: 75}]],
    ['bank_slip', '15', [{days: 30, percent: 100}]],
  ]) {
    const method = await api.post('/payment-methods', {name: kind, kind, maxInstallments: 2, generatesReceivable: true});
    const term = await api.post('/payment-terms', {name: kind, installments});
    cases.push({method, term, code});
  }
  await engine.pull();
  const terms = await localTerms(db);
  // Use a dedicated terminal series for contingency and a separate server series for connected sales.
  const series = async (series, terminalId) =>
    (await api.post(base + '/series', {series, terminalId, model: 65, environment: 'homologation'})).id;
  const local = await series(17, await engine.deviceId());
  const central = await series(18);
  await keepCertificate(db, openCertificate(pfx, password, cnpj, new Date()));
  await prepare(db, apiHttp, storeId, local, central, address);
  let count = 0;
  const scenarios = [null, ...cases].flatMap(plan => [{plan, offline: true}, {plan, offline: false}]);
  for (const {plan, offline} of scenarios) {
    const now = new Date();
    const schedule = plan && localSchedule(terms.find(t => t.id === plan.term.id), '14.00', 2, issueDay(now));
    if (plan) assert.ok(schedule);
    const id = uuid7();
    const cart = {customer: plan ? customer : null, discountPercent: '5', lines: [{key: 'a', productId, name: 'PAO FRANCES', sku: 'SIM',
      allowFraction: false, quantity: '2', unitPrice: '10,00', discountPercent: ''}]};
    const balance = plan
      ? [{paymentMethodId: plan.method.id, amount: '14.00', installments: schedule.length, schedule}]
      : [
          {paymentMethodId: pix, amount: '4.00', installments: 1},
          {paymentMethodId: debit, amount: '4.00', installments: 1, cardBrand: '01', authorizationCode: '123456'},
          {paymentMethodId: credit, amount: '6.00', installments: 2},
        ];
    await recordSale(db, engine, {id, cart, storeId, sellerId, deviceNumber, now, nfce: true,
      signed: {offline, random: b => crypto.getRandomValues(b)}, payments: [
        {paymentMethodId, amount: '5.00', receivedAmount: '10.00', installments: 1}, ...balance]});
    if (offline) assert.ok((await signedPrint(db, id)).nfce.qrCode);
    // Lose each response only after Kestrel has committed. Restart the sender with the same queue.
    const seen = new Map();
    const http = {...apiHttp, async request(method, path, options) {
      const result = await apiHttp.request(method, path, options);
      if (method === 'POST') {
        const body = JSON.stringify(options.body);
        if (!seen.has(path)) {
          seen.set(path, body);
          throw new NetworkError();
        }
        assert.equal(body, seen.get(path));
      }
      return result;
    }};
    // Recreate the sender on every attempt while preserving the SQLite queue across simulated restarts.
    const push = () => new SyncEngine({db, http, platform: 'android'}).push();
    for (let n = 0; n < (offline ? 2 : 4); n++) {
      await assert.rejects(push, NetworkError);
      assert.equal(await hasUnsent(db), true);
    }
    await push();
    const conflicts = (await engine.items()).filter(x => x.status !== 'sent').map(x => [x.kind, x.error]);
    assert.deepEqual(conflicts, []);
    assert.equal(await hasUnsent(db), false);
    const doc = await keptNfce(db, id);
    assert.equal(doc.status, 'pending');
    const job = await api.get(base + '/homologation/dispatches/' + doc.id);
    assert.equal(job.authorizer, 'SP65');
    assert.equal(job.accessKey[34], offline ? '9' : '1');
    assert.equal(job.accessKey, doc.accessKey);
    const documents = await api.get(base + '/simulation/documents');
    assert.deepEqual(documents.filter(d => d.saleId === id).map(d => d.id), [doc.id]);
    const sale = await api.get('/sales-orders/' + id);
    assert.equal(sale.total, '19.00');
    const summary = await api.get('/cash-sessions/' + sale.cashSessionId + '/summary');
    assert.equal(sale.changeAmount, '5.00');
    assert.equal(summary.expected, (50 + 5 * ++count).toFixed(2));
    assert.ok(Array.isArray(summary.pendingDevices));
    assert.equal(summary.refunds, '0.00');
    assert.ok(summary.methods.length > 0);
    for (const method of summary.methods) {
      assert.match(method.paymentMethodId, /^[0-9a-f-]{36}$/);
      assert.match(method.amount, /^\d+\.\d{2}$/);
    }
    if (plan) {
      const dues = await api.get('/financial-installments', {sourceId: id});
      assert.deepEqual(dues.map(p => p.paidAmount), ['5.00', ...schedule.map(() => '0.00')]);
      assert.deepEqual(dues.slice(1).map(p => [p.dueDate, p.amount]), schedule.map(p => [p.dueDate, p.amount]));
      assert.deepEqual(sale.schedule, schedule);
    }
    const xml = await (await rawRequest(base + '/simulation/documents/' + doc.id + '/xml')).text();
    assert.ok(xml.includes('<vTroco>5.00</vTroco>'));
    assert.deepEqual([...xml.matchAll(/<tPag>(\d+)</g)].map(m => m[1]), plan ? ['01', plan.code] : ['01','20','04','03']);
    if (plan) assert.ok(xml.includes('<indPag>1</indPag><tPag>' + plan.code + '</tPag><vPag>14.00</vPag>'));
    if (offline) {
      const note = JSON.parse(seen.get(base + '/homologation/nfce/contingencies'));
      assert.ok(xml === note.signedXml, 'The API must preserve the original terminal XML');
    }
  }
  const profile = base + '/series/' + local + '/offline-profile';
  assert.equal((await api.get(profile)).lastNumber, 1 + cases.length);
  await api.delete('/sync/devices/' + await engine.deviceId());
  await assert.rejects(api.get(profile), error => error.code === 'device_revoked');
  assert.equal((await engine.sync()).outcome, 'revoked');
} finally {
  db.close();
}
