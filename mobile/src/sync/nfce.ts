/**
 * The NFC-e of the sales made on the phone (11 §14, 13 §4.6), as the desktop's (12 §4.4). The
 * certificate is only at the ACBr API, so the nota is issued online: a sale sent at once has its
 * NFC-e asked right after (POST /sales-orders/{id}/nfce); a sale kept on the device has it asked in
 * the outbox (kind nfce), behind the sale, and it goes when the sale goes. The document answered is
 * kept in meta (nfce:{sale}) for Venda concluída; the API follows it with the SEFAZ by itself.
 *
 * "Emitir a NFC-e de cada venda" is a preference of the device (lib/nfcePreference.ts), for the
 * user with fiscal.issue.
 */
import type {FiscalDocument} from '../api/types';
import type {Db} from '../db/types';
import {getMeta, setMeta} from '../db/schema';
import type {SyncEngine} from './engine';

export const NFCE_KIND = 'nfce';

export const nfcePath = (saleId: string) => `/sales-orders/${saleId}/nfce`;

/** Asks the NFC-e of a sale kept here: in the outbox, behind the sale (in the transaction of the caller) */
export function enqueueNfce(engine: SyncEngine, saleId: string, tx?: Db): Promise<string> {
  return engine.enqueue({kind: NFCE_KIND, entityId: saleId, method: 'POST', path: nfcePath(saleId), body: {}}, tx);
}

const key = (saleId: string) => `nfce:${saleId}`;

/** Without the local database (not open yet), the documents of this opening of the app */
const memory = new Map<string, FiscalDocument>();

export async function keepNfce(db: Db | null, doc: FiscalDocument): Promise<void> {
  if (db) await setMeta(db, key(doc.sourceId), JSON.stringify(doc));
  else memory.set(doc.sourceId, doc);
}

export async function keptNfce(db: Db | null, saleId: string): Promise<FiscalDocument | null> {
  if (!db) return memory.get(saleId) ?? null;
  const text = await getMeta(db, key(saleId));
  return text ? (JSON.parse(text) as FiscalDocument) : null;
}

/** The ACBr API still works on it */
export const nfceWaiting = (doc: FiscalDocument) => doc.status === 'pending' || doc.status === 'cancelling';

/** Refused for good: the registration is fixed and the nota asked again */
export const nfceFailed = (doc: FiscalDocument) => doc.status === 'rejected' || doc.status === 'denied' || doc.status === 'error';

/** The messages of the SEFAZ (or of the ACBr API), in one line */
export function nfceMessage(doc: FiscalDocument): string {
  return doc.messages
    .map((m) => {
      const text = [m.description, m.correction].filter(Boolean).join(' ');
      return m.code && m.code !== 'timeout' ? `${m.code}: ${text}` : text;
    })
    .filter((text) => text.trim())
    .join(' · ');
}
