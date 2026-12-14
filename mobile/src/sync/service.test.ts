import type {SyncReport} from './engine';
import {changedEntities, parseEvents, readEvents, type StreamFetch} from './events';
import {SyncService, type Syncer} from './service';

const report = (over: Partial<SyncReport> = {}): SyncReport => ({
  outcome: 'synced',
  pending: 0,
  conflicts: 0,
  held: false,
  syncedAt: '2026-11-24T12:00:00.000Z',
  dataVersion: 'v1',
  ...over,
});

function fakeEngine(next: () => Partial<SyncReport> = () => ({})) {
  const engine = {
    calls: 0,
    async sync() {
      engine.calls++;
      return report(next());
    },
    async deviceNumber() {
      return 14;
    },
  };
  return engine as Syncer & {calls: number};
}

/** Lets the promises of the service settle */
const settle = async () => {
  for (let i = 0; i < 10; i++) await Promise.resolve();
};

describe('the events of the stream', () => {
  it('parses the events, the comments and what is left', () => {
    const {events, rest} = parseEvents('retry: 5000\n: ok\n\nevent: change\ndata: {"entities":["product"]}\n\nevent: ch');
    expect(events).toEqual([
      {event: 'comment', data: ''},
      {event: 'change', data: '{"entities":["product"]}'},
    ]);
    expect(rest).toBe('event: ch');
    expect(changedEntities(events[1])).toEqual(['product']);
    expect(changedEntities({event: 'change', data: 'nada'})).toEqual([]);
    expect(parseEvents('data: a\r\ndata: b\r\n\r\n').events).toEqual([{event: 'message', data: 'a\nb'}]);
  });

  it('reads a stream in chunks until it ends', async () => {
    const chunks = ['retry: 5000\n: ok\n\nevent: change\ndata: {"entities"', ':["sales_order"]}\n\n'];
    const encoder = new TextEncoder();
    const fetchStream: StreamFetch = async (_url, init) => {
      expect(init.headers.Authorization).toBe('Bearer t');
      return {
        status: 200,
        body: {
          getReader: () => ({
            read: async () => (chunks.length ? {done: false, value: encoder.encode(chunks.shift())} : {done: true}),
            cancel: async () => undefined,
          }),
        },
      };
    };
    const seen: string[][] = [];
    const result = await readEvents(fetchStream, 'u', 't', new AbortController().signal, (e) => seen.push(changedEntities(e)));
    expect(result).toEqual({status: 200});
    expect(seen).toEqual([[], ['sales_order']]);
    expect(await readEvents(async () => ({status: 401, body: null}), 'u', 't', new AbortController().signal, () => {})).toEqual({
      status: 401,
    });
  });
});

describe('the service', () => {
  beforeEach(() => jest.useFakeTimers());
  afterEach(() => jest.useRealTimers());

  it('syncs at the start, on its timer and when woken, one at a time', async () => {
    const engine = fakeEngine(() => ({pending: 2}));
    const service = new SyncService({engine, interval: 30_000});
    const states: string[] = [];
    service.subscribe((s) => states.push(s.status));
    service.start();
    await settle();
    expect(engine.calls).toBe(1);
    expect(service.state).toMatchObject({status: 'synced', pending: 2, deviceNumber: 14});
    // Two wakes during a sync: one more after it
    service.wake();
    service.wake();
    service.wake();
    await settle();
    expect(engine.calls).toBe(3);
    jest.advanceTimersByTime(30_000);
    await settle();
    expect(engine.calls).toBe(4);
    expect(states).toContain('syncing');
    service.stop();
    jest.advanceTimersByTime(60_000);
    await settle();
    expect(engine.calls).toBe(4);
  });

  it('wakes when the connection or the app comes back, and rests in the background', async () => {
    const engine = fakeEngine(() => ({outcome: 'offline'}));
    let network: (online: boolean) => void = () => {};
    let appState: (active: boolean) => void = () => {};
    const service = new SyncService({
      engine,
      onNetwork: (l) => ((network = l), () => {}),
      onAppState: (l) => ((appState = l), () => {}),
    });
    service.start();
    await settle();
    expect(service.state.status).toBe('offline');
    network(true);
    await settle();
    expect(engine.calls).toBe(2);
    network(false);
    await settle();
    expect(engine.calls).toBe(2);
    appState(false);
    jest.advanceTimersByTime(120_000);
    await settle();
    expect(engine.calls).toBe(2);
    appState(true);
    await settle();
    expect(engine.calls).toBe(3);
    service.stop();
  });

  it('stops and tells the app when the device was disconnected', async () => {
    const engine = fakeEngine(() => ({outcome: 'revoked'}));
    const ends: string[] = [];
    const service = new SyncService({engine, onEnd: (o) => ends.push(o)});
    service.start();
    await settle();
    expect(ends).toEqual(['revoked']);
    expect(service.state.status).toBe('revoked');
    jest.advanceTimersByTime(60_000);
    await settle();
    expect(engine.calls).toBe(1);
  });

  it('shows the conflicts', async () => {
    const service = new SyncService({engine: fakeEngine(() => ({conflicts: 1}))});
    service.start();
    await settle();
    expect(service.state).toMatchObject({status: 'conflict', conflicts: 1});
    service.stop();
  });

  it('pulls when the stream says something changed, and again after the settle', async () => {
    const engine = fakeEngine();
    let push: ((text: string) => void) | null = null;
    const encoder = new TextEncoder();
    const fetchStream: StreamFetch = async (_url, init) => {
      const queue: string[] = [];
      let waiting: ((v: {done: boolean; value?: Uint8Array}) => void) | null = null;
      push = (text) => {
        if (waiting) {
          waiting({done: false, value: encoder.encode(text)});
          waiting = null;
        } else queue.push(text);
      };
      init.signal.addEventListener('abort', () => waiting?.({done: true}));
      return {
        status: 200,
        body: {
          getReader: () => ({
            read: () =>
              queue.length
                ? Promise.resolve({done: false, value: encoder.encode(queue.shift())})
                : new Promise((resolve) => (waiting = resolve)),
            cancel: async () => undefined,
          }),
        },
      };
    };
    const service = new SyncService({
      engine,
      events: {url: 'u', fetch: fetchStream, token: () => 't', refresh: async () => true},
      followUp: 5_500,
    });
    service.start();
    await settle();
    const start = engine.calls;
    push!('event: change\ndata: {"entities":["product"]}\n\n');
    await settle();
    expect(engine.calls).toBeGreaterThan(start);
    const after = engine.calls;
    jest.advanceTimersByTime(5_500);
    await settle();
    expect(engine.calls).toBe(after + 1);
    service.stop();
  });
});
