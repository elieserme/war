import {ApiError, NetworkError} from '../api/errors';
import {getMeta, migrate, MIGRATIONS} from '../db/schema';
import {memoryDb, testDb} from '../db/testing';
import {mkdtempSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import type {Db} from '../db/types';
import {backoff, type OutboxItem, SyncEngine, type SyncHttp} from './engine';
import {read, searchText} from './mirror';
import {uuid7} from './uuid7';

type Handler = (method: string, path: string, options: {query?: Record<string, unknown>; body?: unknown}) => unknown;

/** A fake API: the calls in order and a handler per call */
function fakeApi(handler: Handler) {
  const calls: {method: string; path: string; query?: Record<string, unknown>; body?: unknown}[] = [];
  const http: SyncHttp = {
    async request<T>(method: string, path: string, options: {query?: Record<string, unknown>; body?: unknown} = {}) {
      calls.push({method, path, ...options});
      return handler(method, path, options) as T;
    },
    async upload<T>(path: string, photo: unknown) {
      calls.push({method: 'UPLOAD', path, body: photo});
      return handler('UPLOAD', path, {body: photo}) as T;
    },
  };
  return {http, calls};
}

const problem = (status: number, code: string, detail = 'Recusado.') => new ApiError(status, {status, code, detail});
const device = (pending: unknown) => ({id: 'd', number: 14, pending});
const empty = {cursor: 'c0', more: false, changes: []};

let db: Db & {close: () => void};
let clock: Date;
const now = () => clock;

beforeEach(async () => {
  db = memoryDb();
  await migrate(db);
  clock = new Date('2026-11-24T12:00:00Z');
});
afterEach(() => db.close());

function engine(http: SyncHttp, owner = 'app') {
  return new SyncEngine({db, http, platform: 'android', deviceName: 'Celular', appVersion: '1.0.0', now, pageSize: 2, owner});
}

/** The routes of a sync with nothing to change but what the test answers */
function routes(more: Partial<Record<string, Handler>> = {}): Handler {
  return (method, path, options) => {
    for (const [prefix, handler] of Object.entries(more)) {
      if (`${method} ${path}`.startsWith(prefix)) return handler!(method, path, options);
    }
    if (method === 'PUT' && path.startsWith('/sync/devices/')) return device((options.body as {pending: number}).pending);
    if (method === 'GET' && path === '/sync/changes') return empty;
    throw new Error(`unexpected ${method} ${path}`);
  };
}

describe('the local database', () => {
  it('applies the migrations once', async () => {
    expect(await migrate(db)).toBe(MIGRATIONS.length);
    expect((await db.first<{user_version: number}>('pragma user_version'))?.user_version).toBe(MIGRATIONS.length);
    expect(await db.first('select cursor from sync_state where id = 1')).toEqual({cursor: null});
  });

  it('loads everything again once when the questionnaire of the orders arrives (migration 3)', async () => {
    const old = memoryDb();
    try {
      // A database of the app before the questionnaire, synced up to a cursor
      for (const [index, sql] of MIGRATIONS.slice(0, 2).entries()) {
        await old.exec(sql);
        await old.exec(`pragma user_version = ${index + 1}`);
      }
      await old.run("update sync_state set cursor = 'c9', synced_at = '2026-11-20T10:00:00Z' where id = 1");
      await old.run("insert into product (id, name, json) values ('p1', 'Café', '{}')");
      expect(await migrate(old)).toBe(MIGRATIONS.length);
      // The cursor goes back to the start; what was loaded stays (the screens still read it)
      expect(await old.first('select cursor, synced_at from sync_state where id = 1')).toEqual({cursor: null, synced_at: '2026-11-20T10:00:00Z'});
      expect(await old.first("select name from product where id = 'p1'")).toEqual({name: 'Café'});
      expect(await old.all('select * from service_order_question')).toEqual([]);
    } finally {
      old.close();
    }
  });

  it('rolls a transaction back when it throws', async () => {
    await expect(
      db.transaction(async (tx) => {
        await tx.run("insert into meta (key, value) values ('a', '1')");
        throw new Error('no');
      }),
    ).rejects.toThrow('no');
    expect(await getMeta(db, 'a')).toBeNull();
  });
});

describe('uuid7', () => {
  it('is a v7 that sorts by time', () => {
    const a = uuid7(1_700_000_000_000);
    const b = uuid7(1_700_000_000_001);
    expect(a).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    expect(a < b).toBe(true);
    expect(a.slice(0, 13)).toBe('018bcfe5-6800');
  });
});

describe('the pull', () => {
  it('loads everything in pages, then only what changed', async () => {
    const pages: Record<string, unknown> = {
      '': {
        cursor: 'c1',
        more: true,
        changes: [
          {entity: 'product', op: 'upsert', id: 'p1', data: {id: 'p1', name: 'Café Pilão', sku: 'CAF', barcode: '789', active: true}},
          {entity: 'store', op: 'upsert', id: 's1', data: {id: 's1', name: 'Loja'}},
        ],
      },
      c1: {
        cursor: 'c2',
        more: false,
        changes: [
          {entity: 'partner', op: 'upsert', id: 'c1', data: {id: 'c1', name: 'José', document: '12345678909', mobile: '(11) 98888-7777'}},
          // The questionnaire of the orders
          {entity: 'service_order_question', op: 'upsert', id: 'q1', data: {id: 'q1', question: 'Liga?', answerType: 'yes_no', options: [], required: true, position: 3, active: true}},
          // A newer API: skipped
          {entity: 'coupon', op: 'upsert', id: 'x', data: {id: 'x'}},
        ],
      },
      c2: {cursor: 'c3', more: false, changes: [{entity: 'product', op: 'delete', id: 'p1'}]},
    };
    const {http, calls} = fakeApi(routes({'GET /sync/changes': (_m, _p, o) => pages[String(o.query?.since ?? '')]}));
    const report = await engine(http).sync();
    expect(report).toMatchObject({outcome: 'synced', pending: 0, conflicts: 0, syncedAt: clock.toISOString()});
    const changes = calls.filter((c) => c.path === '/sync/changes');
    expect(changes.map((c) => c.query)).toEqual([
      {profile: 'mobile', limit: 2, since: undefined, deviceId: await getMeta(db, 'device_id')},
      {profile: 'mobile', limit: 2, since: 'c1', deviceId: await getMeta(db, 'device_id')},
    ]);
    expect(await read(db, 'product', 'p1')).toMatchObject({name: 'Café Pilão'});
    expect(await db.first('select id, position, active from service_order_question')).toEqual({id: 'q1', position: 3, active: 1});
    expect(await read(db, 'service_order_question', 'q1')).toMatchObject({question: 'Liga?', answerType: 'yes_no', required: true});
    expect(await db.first('select sku, barcode, active, search from product')).toEqual({
      sku: 'CAF',
      barcode: '789',
      active: 1,
      search: 'cafe pilao caf 789',
    });
    expect(await db.first('select search from partner')).toEqual({search: 'jose 12345678909 11988887777'});
    expect(await db.first('select cursor from sync_state')).toEqual({cursor: 'c2'});
    // The next sync from the cursor: the delete
    const second = await engine(http).sync();
    expect(await read(db, 'product', 'p1')).toBeNull();
    // What the screens read changed: another version of the data
    expect(second.dataVersion).not.toBe(report.dataVersion);
    // A sync that brings nothing: the same version, though it ended later
    pages.c3 = {cursor: 'c3', more: false, changes: []};
    clock = new Date(clock.getTime() + 30_000);
    const third = await engine(http).sync();
    expect(third.syncedAt).not.toBe(second.syncedAt);
    expect(third.dataVersion).toBe(second.dataVersion);
  });

  it('resumes a reset and deducts only the sale missing from the server', async () => {
    let interrupted = false;
    const {http} = fakeApi(routes({
      'GET /sync/changes': (_m, _p, o) => {
        switch (o.query?.since) {
          case 'old': throw problem(410, 'sync_reset');
          case undefined: return {cursor: 'stock', more: true, changes: [
            {entity: 'product', op: 'upsert', data: {id: 'p'}},
            {entity: 'warehouse', op: 'upsert', data: {id: 'w', storeId: 's'}},
            {entity: 'stock_balance', op: 'upsert', data: {id: 'b', productId: 'p', warehouseId: 'w', quantity: '9.0000', reserved: '1.0000'}},
          ]};
          case 'stock':
            if (!interrupted) {
              interrupted = true;
              throw problem(500, 'internal_error');
            }
            return {cursor: 'done', more: false, changes: [{entity: 'sales_order', op: 'upsert', data: {id: 'accepted', storeId: 's'}}]};
          default: return {cursor: 'done', more: false, changes: []};
        }
      },
    }));
    await db.run("update sync_state set cursor = 'old'");
    const e = engine(http);
    for (const id of ['local', 'accepted']) {
      const body = {id, storeId: 's', warehouseId: 'w', provisional: true, offlineAt: clock.toISOString(),
        items: [{productId: 'p', quantity: '1.2500'}]};
      await db.run('insert into sales_order (id, json) values (?, ?)', [id, JSON.stringify(body)]);
      await e.enqueue({kind: 'sales_order', entityId: id, method: 'POST', path: '/sales-orders', body});
    }
    await expect(e.pull()).rejects.toThrow();
    expect(await read(db, 'stock_balance', 'b')).toMatchObject({quantity: '9.0000'});
    const resumed = engine(http);
    await resumed.pull();
    await resumed.pull();
    expect(await read(db, 'stock_balance', 'b')).toMatchObject({quantity: '7.7500', available: '6.7500'});
    expect(await db.first('select count(*) as n from outbox')).toEqual({n: 2});
  });

  it('loads everything again on 410, keeping what waits in the queue', async () => {
    let reset = false;
    const {http} = fakeApi(
      routes({
        'GET /sync/changes': (_m, _p, o) => {
          if (o.query?.since === 'old' && !reset) {
            reset = true;
            throw problem(410, 'sync_reset');
          }
          return {cursor: 'new', more: false, changes: [{entity: 'store', op: 'upsert', id: 's2', data: {id: 's2', name: 'Nova'}}]};
        },
        'POST /sales-orders': () => {
          throw problem(500, 'internal_error');
        },
      }),
    );
    const e = engine(http);
    await db.run("update sync_state set cursor = 'old'");
    await db.run(`insert into store (id, name, json) values ('s1', 'Velha', '{"id":"s1"}')`);
    // A sale made here, still in the queue
    await db.run(`insert into sales_order (id, code, json) values ('v1', 'M014-000001', '{"id":"v1"}')`);
    await e.enqueue({kind: 'sales_order', entityId: 'v1', method: 'POST', path: '/sales-orders', body: {id: 'v1'}});
    await e.sync();
    expect(await read(db, 'store', 's1')).toBeNull();
    expect(await read(db, 'store', 's2')).toMatchObject({name: 'Nova'});
    expect(await read(db, 'sales_order', 'v1')).toEqual({id: 'v1'});
    expect(await db.first('select cursor from sync_state')).toEqual({cursor: 'new'});
  });
});

describe('the device', () => {
  it('registers with its queue and keeps its number', async () => {
    const {http, calls} = fakeApi(routes());
    const e = engine(http);
    await e.enqueue({kind: 'partner', entityId: 'c1', method: 'POST', path: '/partners', body: {id: 'c1'}});
    // The customer cannot go now: the queue holds
    const {http: offline} = fakeApi(
      routes({
        'POST /partners': () => {
          throw new NetworkError();
        },
      }),
    );
    expect((await engine(offline).sync()).outcome).toBe('offline');
    expect(await e.deviceNumber()).toBe(14);
    const id = await e.deviceId();
    expect(id).toMatch(/^[0-9a-f-]{36}$/);
    expect(await e.deviceId()).toBe(id);
    calls.length = 0;
    // Sent, the device tells the queue again: 1, then 0
    const sent = fakeApi(routes({'POST /partners': () => ({id: 'c1', name: 'José'})}));
    await engine(sent.http).sync();
    const puts = sent.calls.filter((c) => c.method === 'PUT');
    expect(puts.map((c) => c.path)).toEqual([`/sync/devices/${id}`, `/sync/devices/${id}`]);
    expect(puts.map((c) => (c.body as {pending: number}).pending)).toEqual([1, 0]);
    expect(puts[0].body).toEqual({platform: 'android', name: 'Celular', appVersion: '1.0.0', pending: 1});
  });

  it('stops when the device was disconnected or the session ended', async () => {
    const revoked = fakeApi(
      routes({
        'PUT /sync/devices': () => {
          throw problem(401, 'device_revoked');
        },
      }),
    );
    expect((await engine(revoked.http).sync()).outcome).toBe('revoked');
    const ended = fakeApi(
      routes({
        'GET /sync/changes': () => {
          throw problem(401, 'unauthorized');
        },
      }),
    );
    expect((await engine(ended.http).sync()).outcome).toBe('signedOut');
    // The lock was let go
    expect(await getMeta(db, 'sync_lock')).toBeNull();
  });
});

describe('the queue', () => {
  const sale = (id: string) => ({kind: 'sales_order', entityId: id, method: 'POST' as const, path: '/sales-orders', body: {id}});
  const items = () => db.all<OutboxItem>('select * from outbox order by seq');

  it.each(['insufficient_stock', 'cash_session_review', 'payment_schedule_changed'])('keeps %s through reset, restart and a lost reply', async (code) => {
    const directory = mkdtempSync(join(tmpdir(), 'sale-replay-'));
    const path = join(directory, 'queue.sqlite');
    const original = db;
    const body = {id: uuid7(), provisionalCode: 'M014-000031', offlineAt: now().toISOString()};
    const posted: unknown[] = [];
    const effects = new Set<string>();
    const {http} = fakeApi(routes({
      'POST /sales-orders': (_method, _path, options) => {
        posted.push(options.body);
        if (posted.length === 1) throw problem(409, code);
        const id = (options.body as typeof body).id;
        effects.add(id);
        if (posted.length === 2) throw new NetworkError();
        return {id, code: 'PV-000001', status: 'completed'};
      },
      'GET /sync/changes': (_method, _path, options) => {
        if (options.query?.since === 'old') throw problem(410, 'sync_reset');
        return {...empty, cursor: 'new'};
      },
    }));
    async function reopen() {
      if (db !== original) db.close();
      db = testDb(path);
      await migrate(db);
      return engine(http);
    }
    try {
      const first = await reopen();
      await db.run("update sync_state set cursor = 'old'");
      await db.run('insert into sales_order (id, code, json) values (?, ?, ?)', [body.id, body.provisionalCode, JSON.stringify(body)]);
      await first.enqueue({...sale(body.id), body});
      await first.sync();
      const retry = await reopen();
      const [pending] = await items();
      expect(pending.status).toBe('conflict');
      expect(JSON.parse(pending.error!)).toMatchObject({
        code,
        message: expect.stringContaining(code === 'insufficient_stock' ? 'após a reposição' : code === 'payment_schedule_changed' ? 'não repita a cobrança' : 'data original'),
      });
      expect(await read(db, 'sales_order', body.id)).toEqual(body);
      expect(await db.first('select cursor from sync_state')).toEqual({cursor: 'new'});
      await retry.retry(pending.id);
      await retry.sync();
      const last = await reopen();
      expect((await items())[0].status).toBe('pending');
      await last.sync();
      expect(posted).toEqual([body, body, body]);
      expect(effects.size).toBe(1);
      expect((await items())[0].status).toBe('sent');
      expect(await read(db, 'sales_order', body.id)).toMatchObject({code: 'PV-000001'});
    } finally {
      if (db !== original) db.close();
      db = original;
      rmSync(directory, {recursive: true, force: true});
    }
  });

  it('sends in order and the answer replaces the record made here', async () => {
    const {http, calls} = fakeApi(
      routes({
        'POST /partners': (_m, _p, o) => ({...(o.body as object), code: 'CLI-1'}),
        'POST /sales-orders': (_m, _p, o) => ({...(o.body as object), code: 'PV-000101', status: 'completed'}),
      }),
    );
    const e = engine(http);
    await db.transaction(async (tx) => {
      await tx.run(`insert into sales_order (id, code, json) values ('v1', 'M014-000001', '{"id":"v1"}')`);
      await e.enqueue({kind: 'partner', entityId: 'c1', method: 'POST', path: '/partners', body: {id: 'c1'}}, tx);
      await e.enqueue(sale('v1'), tx);
    });
    const report = await e.sync();
    expect(report).toMatchObject({outcome: 'synced', pending: 0, conflicts: 0, held: false});
    expect(calls.filter((c) => c.method === 'POST').map((c) => c.path)).toEqual(['/partners', '/sales-orders']);
    expect(await read(db, 'sales_order', 'v1')).toMatchObject({code: 'PV-000101'});
    expect(await db.first("select code from sales_order where id = 'v1'")).toEqual({code: 'PV-000101'});
    expect((await items()).map((i) => i.status)).toEqual(['sent', 'sent']);
  });

  it('keeps a refused item as a conflict and goes on with the next', async () => {
    const {http} = fakeApi(
      routes({
        'POST /sales-orders': (_m, _p, o) => {
          if ((o.body as {id: string}).id === 'v1') {
            throw new ApiError(422, {status: 422, code: 'validation_error', errors: {payments: ['A soma não confere.']}});
          }
          return o.body;
        },
      }),
    );
    const e = engine(http);
    await e.enqueue(sale('v1'));
    await e.enqueue(sale('v2'));
    const report = await e.sync();
    expect(report).toMatchObject({outcome: 'synced', pending: 0, conflicts: 1});
    const [refused, sent] = await items();
    expect(refused.status).toBe('conflict');
    expect(JSON.parse(refused.error!)).toEqual({
      status: 422,
      code: 'validation_error',
      message: 'A soma não confere.',
      errors: {payments: ['A soma não confere.']},
    });
    expect(sent.status).toBe('sent');
  });

  it.each([
    [503, 'unavailable'],
    [423, 'billing_read_only'],
  ] as const)('holds the queue on %i %s and tries again later', async (status, code) => {
    let fail = true;
    const {http, calls} = fakeApi(
      routes({
        'POST /sales-orders': (_m, _p, o) => {
          if (fail) throw problem(status, code);
          return o.body;
        },
      }),
    );
    const e = engine(http);
    await e.enqueue(sale('v1'));
    await e.enqueue(sale('v2'));
    expect(await e.sync()).toMatchObject({outcome: 'synced', pending: 2, held: true});
    let [first, second] = await items();
    expect(first).toMatchObject({status: 'pending', attempts: 1, next_try_at: '2026-11-24T12:00:05.000Z'});
    expect(second.attempts).toBe(0);
    // Before its time nothing is sent
    calls.length = 0;
    await e.sync();
    expect(calls.filter((c) => c.method === 'POST')).toEqual([]);
    clock = new Date('2026-11-24T12:00:06Z');
    await e.sync();
    [first] = await items();
    expect(first).toMatchObject({attempts: 2, next_try_at: '2026-11-24T12:00:16.000Z'});
    fail = false;
    clock = new Date('2026-11-24T12:00:20Z');
    expect(await e.sync()).toMatchObject({pending: 0, held: false});
    [first, second] = await items();
    expect([first.status, second.status]).toEqual(['sent', 'sent']);
    expect([backoff(1), backoff(2), backoff(3), backoff(10)]).toEqual([5_000, 10_000, 20_000, 300_000]);
  });

  it('counts no try without connection and keeps the queue when the session ends', async () => {
    const offline = fakeApi(
      routes({
        'POST /sales-orders': () => {
          throw new NetworkError();
        },
      }),
    );
    const e = engine(offline.http);
    await e.enqueue(sale('v1'));
    expect((await e.sync()).outcome).toBe('offline');
    expect((await items())[0]).toMatchObject({status: 'pending', attempts: 0, next_try_at: null});
    const ended = fakeApi(
      routes({
        'POST /sales-orders': () => {
          throw problem(401, 'unauthorized');
        },
      }),
    );
    expect((await engine(ended.http).sync()).outcome).toBe('signedOut');
    expect((await items())[0]).toMatchObject({status: 'pending', attempts: 0});
  });

  it('sends a photo as an upload and lets the app erase its file', async () => {
    const {http, calls} = fakeApi(routes({UPLOAD: () => ({id: 'a1'})}));
    const done: string[] = [];
    const e = new SyncEngine({db, http, platform: 'ios', now, onDone: (item) => void done.push(item.kind)});
    const photo = {file: {uri: 'file:///app/photo-queue/1.jpg', name: '1.jpg', type: 'image/jpeg'}, fields: {kind: 'photo'}};
    await e.enqueue({kind: 'photo', entityId: 'o1', method: 'POST', path: '/service-orders/o1/attachments', body: photo});
    await e.sync();
    expect(calls.find((c) => c.method === 'UPLOAD')).toEqual({method: 'UPLOAD', path: '/service-orders/o1/attachments', body: photo});
    expect(done).toEqual(['photo']);
  });

  it('tries a refused item again, or drops it with the record made here', async () => {
    let refuse = true;
    const {http} = fakeApi(
      routes({
        'POST /partners': (_m, _p, o) => o.body,
        'POST /sales-orders': (_m, _p, o) => {
          if (refuse) throw problem(422, 'validation_error');
          return o.body;
        },
      }),
    );
    const done: string[] = [];
    const e = new SyncEngine({db, http, platform: 'ios', now, onDone: (item) => void done.push(item.entity_id)});
    await db.run(`insert into sales_order (id, json) values ('v1', '{"id":"v1"}'), ('v2', '{"id":"v2"}')`);
    await e.enqueue(sale('v1'));
    await e.enqueue(sale('v2'));
    await e.sync();
    expect((await e.counts()).conflicts).toBe(2);
    const [first, second] = await e.items();
    // Corrected: back in the queue, from zero
    refuse = false;
    await e.retry(first.id);
    expect((await items())[0]).toMatchObject({status: 'pending', attempts: 0, error: null});
    await e.sync();
    // Dropped: it never reached the API, so its sale goes too
    expect(await e.discard(second.id)).toBe(true);
    expect(await read(db, 'sales_order', 'v2')).toBeNull();
    expect(await read(db, 'sales_order', 'v1')).toEqual({id: 'v1'});
    // A sent item stays
    expect(await e.discard(first.id)).toBe(false);
    expect((await e.items()).map((i) => i.status)).toEqual(['sent']);
    expect(done).toEqual(['v1', 'v2']);
    await e.enqueue({kind: 'partner', entityId: 'c9', method: 'POST', path: '/partners', body: {id: 'c9'}});
    await e.discardAll();
    expect(await e.counts()).toEqual({pending: 0, conflicts: 0});
  });
});

describe('the purge and the lock', () => {
  it('drops what left the window, never what waits', async () => {
    const {http} = fakeApi(
      routes({
        'POST /sales-orders': () => {
          throw new NetworkError();
        },
      }),
    );
    const e = engine(http);
    await db.exec(`
      insert into sales_order (id, issue_date, json) values ('old', '2026-10-01', '{}'), ('new', '2026-11-20', '{}'), ('queued', '2026-10-01', '{}');
      insert into service_order (id, status, opened_at, json) values
        ('closed', 'delivered', '2026-10-01T10:00:00Z', '{}'), ('open', 'open', '2026-09-01T10:00:00Z', '{}');
      insert into outbox (id, seq, kind, entity_id, method, path, status, created_at, sent_at)
        values ('i1', 1, 'sales_order', 'x', 'POST', '/sales-orders', 'sent', '2026-10-01', '2026-10-01T10:00:00Z');
    `);
    await e.enqueue({kind: 'sales_order', entityId: 'queued', method: 'POST', path: '/sales-orders', body: {}});
    await e.purge();
    expect((await db.all<{id: string}>('select id from sales_order order by id')).map((r) => r.id)).toEqual(['new', 'queued']);
    expect((await db.all<{id: string}>('select id from service_order')).map((r) => r.id)).toEqual(['open']);
    expect(await db.first("select id from outbox where id = 'i1'")).toBeNull();
  });

  it('lets one sync run at a time across the app and the background task', async () => {
    let release!: () => void;
    const waiting = new Promise<void>((resolve) => (release = resolve));
    const {http} = fakeApi(
      routes({
        'GET /sync/changes': async () => {
          await waiting;
          return empty;
        },
      }),
    );
    const app = engine(http, 'app');
    const first = app.sync();
    // The same process shares the running sync
    expect(app.sync()).toBe(first);
    await new Promise((resolve) => setTimeout(resolve, 10));
    // The background task finds the lock
    expect((await engine(http, 'task').sync()).outcome).toBe('busy');
    release();
    expect((await first).outcome).toBe('synced');
    // A lock left by a killed task expires
    await db.run(`insert into meta (key, value) values ('sync_lock', ?)`, [JSON.stringify({owner: 'task', until: clock.getTime() - 1})]);
    expect((await app.sync()).outcome).toBe('synced');
  });
});

describe('searchText', () => {
  it('is lowercase without accents', () => {
    expect(searchText('Ação', null, 'PÃO', undefined, '')).toBe('acao pao');
  });
});

describe('the push token', () => {
  it('goes with the registration when the device has one', async () => {
    const {http, calls} = fakeApi(routes());
    await new SyncEngine({db, http, platform: 'ios', now, pushToken: async () => 'ExponentPushToken[x]'}).sync();
    expect((calls.find((c) => c.method === 'PUT')?.body as {pushToken?: string}).pushToken).toBe('ExponentPushToken[x]');
    calls.length = 0;
    await new SyncEngine({db, http, platform: 'ios', now, pushToken: async () => null}).sync();
    expect(calls.find((c) => c.method === 'PUT')?.body).not.toHaveProperty('pushToken');
  });
});
