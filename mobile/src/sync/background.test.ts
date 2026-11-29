import {migrate} from '../db/schema';
import {memoryDb} from '../db/testing';
import {backgroundSync, type BackgroundDeps} from './background';
import {SyncEngine, type SyncHttp} from './engine';

jest.mock('@react-native-async-storage/async-storage', () => ({}));

const calls: string[] = [];
const http: SyncHttp = {
  async request<T>(method: string, path: string) {
    calls.push(`${method} ${path}`);
    if (path === '/sync/changes') return {cursor: 'c', more: false, changes: []} as T;
    if (path.startsWith('/sync/devices/')) return {id: 'd', number: 1} as T;
    if (path === '/sales-orders') return new Promise<T>(() => {}) as Promise<T>;
    return {} as T;
  },
  upload: async () => undefined as never,
};

async function deps(over: Partial<BackgroundDeps> = {}): Promise<BackgroundDeps & {closed: () => boolean}> {
  const db = memoryDb();
  await migrate(db);
  const engine = new SyncEngine({db, http, platform: 'ios', owner: 'task'});
  let closed = false;
  return {
    active: async () => ({companyId: 'c', userId: 'u'}),
    session: async () => true,
    open: async () => ({db, engine, close: async () => void (closed = true)}),
    unmetered: async () => true,
    closed: () => closed,
    ...over,
  };
}

beforeEach(() => (calls.length = 0));

test('nothing without a session of the app', async () => {
  expect(await backgroundSync(await deps({active: async () => null}))).toBe('idle');
  expect(await backgroundSync(await deps({session: async () => false}))).toBe('idle');
  expect(calls).toEqual([]);
});

test('on Wi-Fi it sends and pulls; on a metered network it only sends', async () => {
  const wifi = await deps();
  expect(await backgroundSync(wifi)).toBe('synced');
  expect(calls.some((c) => c === 'GET /sync/changes')).toBe(true);
  expect(wifi.closed()).toBe(true);
  calls.length = 0;
  expect(await backgroundSync(await deps({unmetered: async () => false}))).toBe('synced');
  expect(calls.some((c) => c === 'GET /sync/changes')).toBe(false);
  expect(calls.some((c) => c.startsWith('PUT /sync/devices/'))).toBe(true);
});

test('it gives up before the time of the system is over', async () => {
  const d = await deps({timeLimit: 20});
  const {engine} = await d.open({companyId: 'c', userId: 'u'});
  await engine.enqueue({kind: 'sales_order', entityId: 'v1', method: 'POST', path: '/sales-orders', body: {}});
  expect(await backgroundSync(d)).toBe('timeout');
  // The database stays open for the sync still running
  expect(d.closed()).toBe(false);
});
