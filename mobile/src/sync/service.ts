/**
 * What keeps the local database in step while the app is open (13 §5.3), as the desktop's
 * TSyncService (12 §5.2): the engine runs on its own every 30 s, when the API says something
 * changed (the SSE of /v1/sync/events; again 5.5 s later, as the API answers a row only 5 s after
 * it was written), when the connection comes back, when the app comes back to the front and when
 * a screen wrote something (wake). In the background the stream and the timer stop; the
 * background task (F13.6) is another story.
 *
 * The stream reconnects with a growing wait (1 s to 60 s); a 401 renews the token and connects
 * at once. A sync that ends the session (401) or finds the device disconnected stops everything
 * and tells the app (onEnd).
 */
import type {SyncReport} from './engine';
import {changedEntities, readEvents, type StreamFetch} from './events';

export type SyncStatus = 'starting' | 'synced' | 'syncing' | 'offline' | 'conflict' | 'signedOut' | 'revoked';

export interface SyncState {
  status: SyncStatus;
  /** Items still to go up */
  pending: number;
  /** Items the API refused */
  conflicts: number;
  /** An item waits for a retry (the API failed) */
  held: boolean;
  /** When the last pull ended */
  syncedAt: string | null;
  /** SyncReport.dataVersion of the last sync: it changes when what the screens read changed */
  dataVersion: string | null;
  /** The number of the device for the provisional codes (null until the first registration) */
  deviceNumber: number | null;
}

export interface Syncer {
  sync(): Promise<SyncReport>;
  deviceNumber(): Promise<number | null>;
}

export interface EventSource {
  url: string;
  fetch: StreamFetch;
  /** The access token now */
  token: () => string | null;
  /** Renews the token after a 401: false when the session is over */
  refresh: () => Promise<boolean>;
}

export interface ServiceOptions {
  engine: Syncer;
  events?: EventSource;
  /** NetInfo: called with true when the connection comes back; answers the unsubscribe */
  onNetwork?: (listener: (online: boolean) => void) => () => void;
  /** AppState: called with true when the app comes to the front, false when it leaves it */
  onAppState?: (listener: (active: boolean) => void) => () => void;
  /** The session is over or the device was disconnected */
  onEnd?: (outcome: 'signedOut' | 'revoked') => void;
  interval?: number;
  followUp?: number;
}

const wait = (ms: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    if (signal.aborted) {
      resolve();
      return;
    }
    const onAbort = () => {
      clearTimeout(timer);
      resolve();
    };
    const timer = setTimeout(() => {
      signal.removeEventListener('abort', onAbort);
      resolve();
    }, ms);
    signal.addEventListener('abort', onAbort, {once: true});
  });

export class SyncService {
  private current: SyncState = {status: 'starting', pending: 0, conflicts: 0, held: false, syncedAt: null, dataVersion: null, deviceNumber: null};
  private readonly listeners = new Set<(state: SyncState) => void>();
  private running = false;
  private again = false;
  private active = false;
  private foreground = true;
  private timer: ReturnType<typeof setInterval> | undefined;
  private followUps = new Set<ReturnType<typeof setTimeout>>();
  private stream: AbortController | undefined;
  private unsubscribe: (() => void)[] = [];
  private readonly interval: number;
  private readonly followUp: number;

  constructor(private readonly options: ServiceOptions) {
    this.interval = options.interval ?? 30_000;
    this.followUp = options.followUp ?? 5_500;
  }

  get state(): SyncState {
    return this.current;
  }

  subscribe(listener: (state: SyncState) => void): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  start(): void {
    if (this.active) return;
    this.active = true;
    if (this.options.onNetwork) {
      this.unsubscribe.push(this.options.onNetwork((online) => online && this.wake()));
    }
    if (this.options.onAppState) {
      this.unsubscribe.push(
        this.options.onAppState((active) => {
          this.foreground = active;
          if (active) this.resume();
          else this.pause();
        }),
      );
    }
    this.resume();
  }

  stop(): void {
    this.active = false;
    this.pause();
    for (const off of this.unsubscribe.splice(0)) off();
  }

  /** A sync now; while one runs, another right after it */
  wake(): void {
    if (!this.active) return;
    if (this.running) {
      this.again = true;
      return;
    }
    void this.run();
  }

  private resume() {
    if (!this.active || !this.foreground) return;
    if (!this.timer) this.timer = setInterval(() => this.wake(), this.interval);
    if (this.options.events && !this.stream) {
      this.stream = new AbortController();
      void this.listen(this.options.events, this.stream.signal);
    }
    this.wake();
  }

  private pause() {
    clearInterval(this.timer);
    this.timer = undefined;
    for (const t of this.followUps) clearTimeout(t);
    this.followUps.clear();
    this.stream?.abort();
    this.stream = undefined;
  }

  private set(next: Partial<SyncState>) {
    this.current = {...this.current, ...next};
    for (const listener of this.listeners) listener(this.current);
  }

  private async run(): Promise<void> {
    this.running = true;
    this.set({status: 'syncing'});
    try {
      do {
        this.again = false;
        const report = await this.options.engine.sync();
        const deviceNumber = await this.options.engine.deviceNumber();
        const {pending, conflicts, held, syncedAt, dataVersion} = report;
        let status: SyncStatus;
        switch (report.outcome) {
          case 'offline':
            status = 'offline';
            break;
          case 'signedOut':
          case 'revoked':
            status = report.outcome;
            break;
          default:
            status = conflicts > 0 ? 'conflict' : 'synced';
        }
        // busy: the background task syncs now; the state stays as it was
        if (report.outcome === 'busy') this.set({pending, conflicts, deviceNumber});
        else this.set({status, pending, conflicts, held, syncedAt, dataVersion, deviceNumber});
        if (report.outcome === 'signedOut' || report.outcome === 'revoked') {
          this.stop();
          this.options.onEnd?.(report.outcome);
          return;
        }
      } while (this.again && this.active);
    } catch {
      // A failure of the database or a bug: the next wake tries again
      this.set({status: 'offline'});
    } finally {
      this.running = false;
    }
  }

  /** The stream of the events, connected again until stopped */
  private async listen(source: EventSource, signal: AbortSignal): Promise<void> {
    let delay = 1_000;
    let consecutive401 = 0;
    while (!signal.aborted) {
      const token = source.token();
      let status = 0;
      if (token) {
        let opened = false;
        try {
          ({status} = await readEvents(source.fetch, source.url, token, signal, (event) => {
            // The stream is up: the waits start over, and what changed while it was down is pulled
            delay = 1_000;
            consecutive401 = 0;
            if (!opened) {
              opened = true;
              this.wake();
            }
            if (event.event === 'comment') return;
            if (changedEntities(event).length) this.changed();
          }));
        } catch {
          status = 0;
        }
      }
      if (signal.aborted) return;
      if (status === 401) {
        consecutive401++;
        if (!(await source.refresh())) return;
        // Immediate retry once on token expiry; if 401 persists (e.g. device_revoked), back off cleanly.
        if (consecutive401 === 1) continue;
      } else {
        consecutive401 = 0;
      }
      await wait(delay, signal);
      delay = Math.min(delay * 2, 60_000);
    }
  }

  /** Something changed in the company: pull now and once more after the API's settle */
  private changed() {
    this.wake();
    const timer = setTimeout(() => {
      this.followUps.delete(timer);
      this.wake();
    }, this.followUp);
    this.followUps.add(timer);
  }
}
