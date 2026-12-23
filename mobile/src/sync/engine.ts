/**
 * The sync of the app with the API (13 §5.3), without screens or timers, as the desktop's
 * TSyncEngine (12 §5): register the device, send the queue, pull what changed, drop what is old.
 *
 * - Register: PUT /v1/sync/devices/{id} with the items still to arrive (the closing of the cash
 *   session warns about them); the answer gives the device's number for the provisional codes.
 * - Send: the outbox in the order it was made. Sent, the API's answer replaces the local record.
 *   A 4xx (but 401, 408, 429) is a conflict: it stops being tried and the next ones go on. A 5xx,
 *   408 or 429 is tried again later (5 s, 10 s, 20 s... up to 5 min) and holds the next ones, so
 *   the order is kept. Without connection nothing counts as a try. A 401 stops everything (the
 *   session is over) and keeps the queue. The NFC-e of a sale (kind nfce, nfce.ts) waits for its
 *   sale; its document is kept in meta, and a 409 fiscal_document_exists (issued already) is sent.
 * - Pull: GET /v1/sync/changes?profile=mobile from the cursor, each page and its cursor in one
 *   transaction. 410 sync_reset empties the mirrors (not what waits in the queue) and loads again.
 * - Drop: the sales and closed orders older than the 30 days of the profile, and the items sent
 *   more than 30 days ago; never what waits in the queue.
 *
 * Only one sync runs at a time, in the app and in the background task (F13.6): a lock in meta
 * with a deadline, so a task killed mid-sync does not hold it forever.
 */
import {restorePendingStock} from './sale';
import {ApiError, NetworkError} from '../api/errors';
import type {Db} from '../db/types';
import {getMeta, setMeta} from '../db/schema';
import {clearMirrors, knows, remove, upsert} from './mirror';
import {discardItem, dropContingency, NFCE_DISCARD_KIND, refreshStation} from './contingency';
import {keepNfce, NFCE_KIND} from './nfce';
import {confirmSigned, isSigned, protectedSale, sendSigned, followSigned} from './signed';
import {uuid7} from './uuid7';

export type Query = Record<string, string | number | undefined>;

/** The calls of the engine: the app's API client (client.ts) or a fake in the tests */
export interface SyncHttp {
  request<T>(method: string, path: string, options?: {query?: Query; body?: unknown}): Promise<T>;
  /** A photo of a service order (multipart), for the outbox items of kind photo */
  upload<T>(path: string, photo: PhotoBody): Promise<T>;
}

export interface OutboxItem {
  id: string;
  seq: number;
  kind: string;
  entity_id: string;
  method: string;
  path: string;
  body: string | null;
  status: 'pending' | 'sent' | 'conflict';
  attempts: number;
  next_try_at: string | null;
  error: string | null;
  created_at: string;
  sent_at: string | null;
}

/** What a refused item keeps: the API's message and the fields */
export interface OutboxError {
  status: number;
  code?: string;
  message: string;
  errors?: Record<string, string[]>;
}

/** The body of an outbox item of kind photo: the file kept by the app and the other fields */
export interface PhotoBody {
  file: {uri: string; name: string; type: string};
  fields?: Record<string, string>;
}

export interface NewItem {
  kind: string;
  entityId: string;
  method: 'POST' | 'PUT';
  path: string;
  body: unknown;
}

export type SyncOutcome =
  /** Everything sent that could be, and pulled */
  | 'synced'
  /** No connection: nothing done, the queue waits */
  | 'offline'
  /** The session is over (401): sign in again */
  | 'signedOut'
  /** The device was disconnected by its user or an admin: erase and sign in again */
  | 'revoked'
  /** Another sync holds the lock */
  | 'busy';

export interface SyncReport {
  outcome: SyncOutcome;
  pending: number;
  conflicts: number;
  /** The queue waits for a retry (5xx, 408, 429) */
  held: boolean;
  syncedAt: string | null;
  /**
   * What the local data is made of now: the cursor of the pull and what the queue sent or had
   * refused. The same as before, nothing the screens read has changed (a pull that brought
   * nothing still moves syncedAt)
   */
  dataVersion: string;
}

interface ChangesPage {
  cursor: string;
  more: boolean;
  changes: {entity: string; op: 'upsert' | 'delete'; id: string; data?: Record<string, unknown>}[];
}

interface DeviceView {
  id: string;
  number: number;
}

export interface EngineOptions {
  db: Db;
  http: SyncHttp;
  platform: 'ios' | 'android';
  deviceName?: string | null;
  appVersion?: string | null;
  now?: () => Date;
  /** Changes per call */
  pageSize?: number;
  /** Who holds the lock: the app or the background task */
  owner?: string;
  /** An item went up or was discarded: the app erases what it kept for it (the file of a photo) */
  onDone?: (item: OutboxItem) => void | Promise<void>;
  /** The token of the silent push (13 §3.4); null when there is none (the API keeps the one it has) */
  pushToken?: () => Promise<string | null>;
}

const PROFILE = 'mobile';
/** The window of the profile mobile (13 §3.2) */
export const WINDOW_DAYS = 30;
const LOCK_MS = 90_000;
const MAX_PAGES = 1000;
const DAY = 24 * 60 * 60 * 1000;

/** The wait before trying again an item that failed n times: 5 s, 10 s, 20 s... up to 5 min */
export function backoff(attempts: number): number {
  return Math.min(5_000 * 2 ** Math.max(attempts - 1, 0), 300_000);
}

/** A 5xx, 408 or 429: the server may take it later */
function retriable(status: number): boolean {
  return status >= 500 || status === 408 || status === 429;
}

class Stop extends Error {
  constructor(readonly outcome: SyncOutcome) {
    super(outcome);
  }
}

export class SyncEngine {
  private readonly db: Db;
  private readonly http: SyncHttp;
  private readonly now: () => Date;
  private readonly pageSize: number;
  private readonly owner: string;
  private running: Promise<SyncReport> | null = null;

  constructor(private readonly options: EngineOptions) {
    this.db = options.db;
    this.http = options.http;
    this.now = options.now ?? (() => new Date());
    this.pageSize = options.pageSize ?? 500;
    this.owner = options.owner ?? 'app';
  }

  /** The id of this install, made once */
  async deviceId(): Promise<string> {
    let id = await getMeta(this.db, 'device_id');
    if (!id) {
      id = uuid7(this.now().getTime());
      await setMeta(this.db, 'device_id', id);
    }
    return id;
  }

  /** The number the API gave the device (null until the first registration) */
  async deviceNumber(): Promise<number | null> {
    const text = await getMeta(this.db, 'device_number');
    return text ? Number(text) : null;
  }

  /**
   * Adds an item to the queue: in tx when given, so the record made here and its item are
   * written together (13 §4.1)
   */
  async enqueue(item: NewItem, tx: Db = this.db): Promise<string> {
    const id = uuid7(this.now().getTime());
    await tx.run(
      `insert into outbox (id, seq, kind, entity_id, method, path, body, created_at)
       values (?, (select coalesce(max(seq), 0) + 1 from outbox), ?, ?, ?, ?, ?, ?)`,
      [id, item.kind, item.entityId, item.method, item.path, JSON.stringify(item.body), this.now().toISOString()],
    );
    return id;
  }

  async counts(): Promise<{pending: number; conflicts: number}> {
    const rows = await this.db.all<{status: string; n: number}>(
      "select status, count(*) as n from outbox where status <> 'sent' group by status",
    );
    const of = (status: string) => Number(rows.find((r) => r.status === status)?.n ?? 0);
    return {pending: of('pending'), conflicts: of('conflict')};
  }

  async syncedAt(): Promise<string | null> {
    return (await this.db.first<{synced_at: string | null}>('select synced_at from sync_state where id = 1'))?.synced_at ?? null;
  }

  /** One sync at a time in this process; the lock keeps out the other process */
  /**
   * pull false: only the queue goes up and the device registers (the background task on a
   * metered network, 13 §7)
   */
  sync(options: {pull?: boolean} = {}): Promise<SyncReport> {
    if (!this.running) {
      this.running = this.syncOnce(options.pull ?? true).finally(() => {
        this.running = null;
      });
    }
    return this.running;
  }

  private async report(outcome: SyncOutcome, held = false): Promise<SyncReport> {
    const counts = await this.counts();
    const made = await this.db.first<{cursor: string | null; sent: string | null}>(
      "select (select cursor from sync_state where id = 1) as cursor, (select max(sent_at) from outbox where status = 'sent') as sent",
    );
    const dataVersion = [made?.cursor ?? "", made?.sent ?? "", counts.pending, counts.conflicts].join("|");
    return {outcome, held, ...counts, syncedAt: await this.syncedAt(), dataVersion};
  }

  private async syncOnce(pull: boolean): Promise<SyncReport> {
    if (!(await this.lock())) return this.report('busy');
    try {
      const before = await this.counts();
      await this.register(before.pending + before.conflicts);
      await this.station();
      const held = await this.push();
      if (!held) {
        try {
          await followSigned(this.db, this.http);
        } catch (error) {
          this.fail(error);
        }
      }
      const after = await this.counts();
      if (after.pending + after.conflicts !== before.pending + before.conflicts) {
        await this.register(after.pending + after.conflicts);
      }
      if (pull) {
        await this.pull();
        await this.purge();
      }
      return this.report('synced', held);
    } catch (error) {
      if (error instanceof Stop) return this.report(error.outcome);
      if (error instanceof NetworkError) return this.report('offline');
      throw error;
    } finally {
      await this.unlock();
    }
  }

  /** Maps the errors that end a sync */
  private fail(error: unknown): never {
    if (error instanceof ApiError && error.status === 401) {
      throw new Stop(error.code === 'device_revoked' ? 'revoked' : 'signedOut');
    }
    throw error;
  }

  async register(pending: number): Promise<number> {
    const id = await this.deviceId();
    const pushToken = await this.options.pushToken?.().catch(() => null);
    let device: DeviceView;
    try {
      device = await this.http.request<DeviceView>('PUT', `/sync/devices/${id}`, {
        body: {
          platform: this.options.platform,
          name: this.options.deviceName ?? null,
          appVersion: this.options.appVersion ?? null,
          pending,
          ...(pushToken ? {pushToken} : {}),
        },
      });
    } catch (error) {
      this.fail(error);
    }
    await setMeta(this.db, 'device_number', String(device.number));
    return device.number;
  }

  /**
   * Online: the device as a PDV of the NFC-e in contingência, when it keeps the certificate
   * (contingency.ts); the contingency it was in ends
   */
  private async station(): Promise<void> {
    try {
      await refreshStation(this.db, this.http, await this.deviceId(), this.options.deviceName || `Celular ${this.options.platform}`);
    } catch (error) {
      if (error instanceof NetworkError) throw error;
      this.fail(error);
    }
  }

  /** Sends the queue in order; true when an item waits for a retry and holds the rest */
  async push(): Promise<boolean> {
    const items = await this.db.all<OutboxItem>("select * from outbox where status = 'pending' order by seq");
    for (const item of items) {
      const now = this.now();
      if (item.next_try_at && new Date(item.next_try_at) > now) return true;
      // The NFC-e of a sale the API refused waits for it (corrected and sent again, or discarded with it)
      if (item.kind === NFCE_KIND) {
        const sale = await this.db.first<{n: number}>(
          "select count(*) as n from outbox where kind = 'sales_order' and entity_id = ? and status <> 'sent'",
          [item.entity_id],
        );
        if (Number(sale?.n)) continue;
      }
      // A long queue keeps the lock: without it the background task would send the same items
      await this.lock();
      let answer: unknown;
      try {
        answer = await this.send(item);
      } catch (error) {
        if (error instanceof NetworkError) throw error;
        // Issued already: the answer of an earlier try was lost; the API has it. A number discarded
        // here that is of a nota at the API (the sale arrived, its answer was lost) is not inutilized.
        if (
          error instanceof ApiError &&
          ((item.kind === NFCE_KIND && item.path.startsWith('/sales-orders/') && error.code === 'fiscal_document_exists') ||
            (item.kind === NFCE_DISCARD_KIND && error.code === 'fiscal_number_used'))
        ) {
          await this.db.run("update outbox set status = 'sent', sent_at = ?, error = null, next_try_at = null where id = ?", [
            now.toISOString(),
            item.id,
          ]);
          continue;
        }
        if (error instanceof ApiError && error.status === 401) this.fail(error);
        const status = error instanceof ApiError ? error.status : 0;
        const attempts = item.attempts + 1;
        const saved: OutboxError =
          error instanceof ApiError
            ? {status, code: error.code, message: error.message, errors: error.problem.errors}
            : {status, message: error instanceof Error ? error.message : String(error)};
        // Non-ApiError local failures (e.g. missing photo file or corrupt payload) and non-retriable
        // 4xx responses go to 'conflict' so they never permanently head-of-line block newer sales/OS.
        if (item.kind === 'sales_order' && status === 409) {
          if (saved.code === 'insufficient_stock') saved.message = 'Estoque insuficiente. Confira o saldo e reenvie a mesma venda após a reposição. ' + saved.message;
          if (saved.code === 'payment_schedule_changed') saved.message = 'Confira os vencimentos com o responsável. Preserve a venda e não repita a cobrança. ' + saved.message;
          if (saved.code === 'cash_session_review') saved.message = 'Confira o caixa da venda com o responsável pelo fechamento. Não registre outra venda nem altere a data original. ' + saved.message;
        }
        const billingHold = status === 423 && saved.code === 'billing_read_only';
        if (!(error instanceof ApiError) || (!billingHold && !retriable(status))) {
          await this.db.run("update outbox set status = 'conflict', attempts = ?, error = ? where id = ?", [
            attempts,
            JSON.stringify(saved),
            item.id,
          ]);
          continue;
        }
        const next = new Date(now.getTime() + backoff(attempts)).toISOString();
        await this.db.run('update outbox set attempts = ?, next_try_at = ?, error = ? where id = ?', [
          attempts,
          next,
          JSON.stringify(saved),
          item.id,
        ]);
        return true;
      }
      await this.db.transaction(async (tx) => {
        await tx.run("update outbox set status = 'sent', sent_at = ?, error = null, next_try_at = null where id = ?", [
          now.toISOString(),
          item.id,
        ]);
        // The API's record (the final code) takes the place of the one made here
        if (knows(item.kind) && answer && typeof answer === 'object' && 'id' in answer) {
          await upsert(tx, item.kind, answer as Record<string, unknown>);
        }
        if (item.kind === NFCE_KIND && answer && typeof answer === 'object' && 'sourceId' in answer) {
          const doc = answer as Parameters<typeof keepNfce>[1];
          if (isSigned(doc)) await confirmSigned(tx, doc);
          await keepNfce(tx, doc);
        }
      });
      await this.done(item);
    }
    return false;
  }

  private async done(item: OutboxItem): Promise<void> {
    try {
      await this.options.onDone?.(item);
    } catch {
      // A file that could not be erased stays in the app's folder
    }
  }

  /** What has not arrived (pending and refused) and the last items sent, newest first */
  async items(sentLimit = 20): Promise<OutboxItem[]> {
    const waiting = await this.db.all<OutboxItem>("select * from outbox where status <> 'sent' order by seq");
    const sent = await this.db.all<OutboxItem>("select * from outbox where status = 'sent' order by seq desc limit ?", [
      sentLimit,
    ]);
    return [...waiting, ...sent];
  }

  /** A refused item goes back to the queue (corrected, or to try again) */
  async retry(id: string): Promise<void> {
    await this.db.run(
      "update outbox set status = 'pending', attempts = 0, next_try_at = null, error = null where id = ? and status <> 'sent'",
      [id],
    );
  }

  /**
   * Drops an item that never reached the API (13 §5.4), with the record made here for it: it
   * never existed for the API. A sent item is not dropped.
   */
  async discard(id: string): Promise<boolean> {
    const item = await this.db.first<OutboxItem>("select * from outbox where id = ? and status <> 'sent'", [id]);
    if (!item) return false;
    if ((item.kind === NFCE_KIND || item.kind === 'sales_order') && await protectedSale(this.db, item.entity_id)) return false;
    await this.db.transaction(async (tx) => {
      await tx.run('delete from outbox where id = ?', [id]);
      // A sale that never arrived takes the NFC-e asked for it
      if (item.kind === 'sales_order') {
        await tx.run("delete from outbox where kind = ? and entity_id = ? and status <> 'sent'", [NFCE_KIND, item.entity_id]);
      }
      // The NFC-e printed off-line goes with it: its number is inutilized at the API (11 §14.6),
      // by an item of its own in the queue
      if (item.kind === 'sales_order' || item.kind === NFCE_KIND) {
        const note = await dropContingency(tx, item.entity_id);
        if (note) await this.enqueue(discardItem(note), tx);
      }
      const others = await tx.first<{n: number}>("select count(*) as n from outbox where entity_id = ? and status <> 'sent'", [
        item.entity_id,
      ]);
      if (knows(item.kind) && !Number(others?.n)) await remove(tx, item.kind, item.entity_id);
    });
    await this.done(item);
    return true;
  }

  /**
   * Signing out anyway (13 §4.4): everything that did not arrive is dropped, but the numbers of the
   * NFC-e printed off-line, which go to the API to be inutilized (releaseNumbers)
   */
  async discardAll(): Promise<void> {
    for (const item of await this.db.all<OutboxItem>("select * from outbox where status <> 'sent' and kind <> ?", [
      NFCE_DISCARD_KIND,
    ])) {
      await this.discard(item.id);
    }
  }

  /**
   * Before the database is erased: the queue dropped (discardAll) and the numbers of the NFC-e
   * printed off-line sent to be inutilized, as far as the connection lets (a failure is ignored:
   * the numbers are inutilized by hand in Configurações › Fiscal)
   */
  async releaseNumbers(): Promise<void> {
    await this.discardAll();
    try {
      await this.push();
    } catch {
      // offline, or the API refused: nothing else to do before erasing
    }
  }

  private send(item: OutboxItem): Promise<unknown> {
    const body = item.body === null ? undefined : JSON.parse(item.body);
    if (item.kind === NFCE_KIND && body?.sp65) return sendSigned(this.db, this.http, item.entity_id, body.sp65);
    if (item.kind === 'photo') return this.http.upload(item.path, body);
    return this.http.request(item.method, item.path, {body});
  }

  /** Pulls what changed since the cursor, page by page */
  async pull(): Promise<void> {
    const deviceId = await this.deviceId();
    let cursor = (await this.db.first<{cursor: string | null}>('select cursor from sync_state where id = 1'))?.cursor ?? null;
    let reset = false;
    for (let pages = 0; pages < MAX_PAGES; pages++) {
      let page: ChangesPage;
      try {
        page = await this.http.request<ChangesPage>('GET', '/sync/changes', {
          query: {profile: PROFILE, limit: this.pageSize, since: cursor ?? undefined, deviceId},
        });
      } catch (error) {
        if (error instanceof ApiError && error.status === 410 && !reset) {
          // Another scope (stores, permissions) or an old cursor: load everything again
          reset = true;
          cursor = null;
          await this.db.transaction(async (tx) => {
            await tx.run(`insert or replace into meta (key, value)
              select 'sync_reset_sales', json_group_array(entity_id) from outbox
              where kind = 'sales_order' and status <> 'sent'`);
            await clearMirrors(tx, true);
            await tx.run('update sync_state set cursor = null, synced_at = null where id = 1');
          });
          continue;
        }
        this.fail(error);
      }
      await this.db.transaction(async (tx) => {
        for (const change of page.changes) {
          if (!knows(change.entity)) continue;
          if (change.op === 'delete') await remove(tx, change.entity, change.id);
          else if (change.data) await upsert(tx, change.entity, change.data);
        }
        if (!page.more) await restorePendingStock(tx);
        await tx.run('update sync_state set cursor = ? where id = 1', [page.cursor]);
      });
      cursor = page.cursor;
      if (!page.more) break;
      // A long first load keeps the lock
      await this.lock();
    }
    await this.db.run('update sync_state set synced_at = ? where id = 1', [this.now().toISOString()]);
  }

  /** Drops the sales and closed orders out of the window and the items sent long ago */
  async purge(): Promise<void> {
    const now = this.now().getTime();
    const since = new Date(now - WINDOW_DAYS * DAY).toISOString();
    const waiting = "select entity_id from outbox where status <> 'sent'";
    await this.db.run(`delete from sales_order where issue_date < ? and id not in (${waiting})`, [since.slice(0, 10)]);
    await this.db.run(
      `delete from service_order where status in ('delivered', 'cancelled') and opened_at < ? and id not in (${waiting})`,
      [since],
    );
    await this.db.run("delete from outbox where status = 'sent' and sent_at < ?", [since]);
    // The NFC-e kept for Venda concluída (nfce.ts)
    await this.db.run("delete from meta where key like 'nfce:%' and json_extract(value, '$.sp65') is null and json_extract(value, '$.createdAt') < ?", [since]);
    await this.db.run("delete from meta where key like 'nfce_note:%' and json_extract(value, '$.createdAt') < ?", [since]);
  }

  private async lock(): Promise<boolean> {
    const now = this.now().getTime();
    return this.db.transaction(async (tx) => {
      const held = await getMeta(tx, 'sync_lock');
      if (held) {
        const {owner, until} = JSON.parse(held) as {owner: string; until: number};
        if (owner !== this.owner && until > now) return false;
      }
      await setMeta(tx, 'sync_lock', JSON.stringify({owner: this.owner, until: now + LOCK_MS}));
      return true;
    });
  }

  private async unlock(): Promise<void> {
    await this.db.transaction(async (tx) => {
      const held = await getMeta(tx, 'sync_lock');
      if (held && (JSON.parse(held) as {owner: string}).owner === this.owner) {
        await tx.run("delete from meta where key = 'sync_lock'");
      }
    });
  }
}
