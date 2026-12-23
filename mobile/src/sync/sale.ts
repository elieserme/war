/**
 * The sale made on the phone (13 §4.1), as the desktop's uSale (12 §4.1): written in one
 * transaction with its outbox item, its provisional code (M014-000031) and the local balance
 * taken out of the store's default warehouse, until the sync brings the API's. The totals are the
 * app's (shared/sale.ts, the rules of the API); the API checks them again when the sale arrives.
 *
 * The receipt of a sale not sent yet is made here too (localPrint), with the company and store
 * of the last receipt printed online, or what the device knows of them.
 */
import type {CashSession, PaymentMethod, SalesOrder, SalesPayment, SalesPrint} from '../api/types';
import type {Db} from '../db/types';
import {getMeta, setMeta} from '../db/schema';
import {cents, fromCents, parseDecimal} from '../shared/format';
import {cartTotals, itemsBody, type Cart, type CartLine} from '../shared/sale';
import {amountInWords} from '../shared/words';
import {settlement, TerminalError} from './nfceXml';
import {queueSigned, terminal, signedPrint} from './signed';
import {uuid7, type Random} from './uuid7';
import type {SyncEngine} from './engine';
import {read, upsert} from './mirror';
import {checkSchedule, issueDay} from './paymentPlan';
import {contingencyBody, contingencyNote, issueContingency, withContingency} from './contingency';
import {enqueueNfce, NFCE_KIND, nfcePath} from './nfce';

type Json = Record<string, unknown>;

/** The provisional code: M, the device's number, the sequence of the device (12 §4.1) */
export function provisionalCode(device: number, n: number): string {
  return `M${String(device).padStart(3, '0')}-${String(n).padStart(6, '0')}`;
}

/** The open cash session of the user in the store, as the last sync brought it */
export async function openSession(db: Db, storeId: string, userId: string): Promise<CashSession | null> {
  const rows = await db.all<{json: string}>("select json from cash_session where store_id = ? and status = 'open'", [storeId]);
  const sessions = rows.map((row) => JSON.parse(row.json) as CashSession);
  return sessions.find((session) => session.operatorId === userId) ?? null;
}

/** The active methods of the PDV, in their order, as the last sync brought them */
export async function posMethods(db: Db): Promise<PaymentMethod[]> {
  const rows = await db.all<{json: string}>('select json from payment_method where active = 1');
  return rows
    .map((row) => JSON.parse(row.json) as PaymentMethod)
    .filter((method) => method.availableInPos)
    .sort((a, b) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name));
}

export interface OfflineSale {
  /** The id of the sale (UUIDv7), made by the app */
  id: string;
  cart: Cart;
  storeId: string;
  sellerId: string;
  payments: SalesPayment[];
  /** The number of the device (PUT /sync/devices) */
  deviceNumber: number;
  now: Date;
  /** The NFC-e is asked too, behind the sale in the outbox (11 §14, nfce.ts) */
  nfce?: boolean;
  signed?: {offline: boolean; random: Random};
  /**
   * With the certificate kept on the phone, the NFC-e is issued here in contingência off-line
   * (contingency.ts): the signature of its QR code and the random of its cNF
   */
  contingency?: {sign: (text: string) => string; random: (bytes: Uint8Array) => Uint8Array};
}

/** The default warehouse of the store (the first one when none is marked) */
async function warehouseOf(db: Db, storeId: string): Promise<string | null> {
  const rows = await db.all<{id: string; json: string}>('select id, json from warehouse where store_id = ?', [storeId]);
  const warehouses = rows.map((row) => ({id: row.id, ...(JSON.parse(row.json) as {isDefault?: boolean; active?: boolean})}));
  const active = warehouses.filter((w) => w.active !== false);
  return (active.find((w) => w.isDefault) ?? active[0])?.id ?? null;
}

/** Each line in cents: round2(quantity × price) and its discount, as cartTotals */
function lineAmounts(cart: Cart): {gross: number[]; discounts: number[]} {
  const body = itemsBody(cart.lines);
  const gross = body.map((item) => Math.round(Number((Number(item.quantity) * cents(item.unitPrice)).toPrecision(15))));
  const discounts = body.map((item, i) => Math.round(Number(((gross[i] * (Number(item.discountPercent) || 0)) / 100).toPrecision(15))));
  return {gross, discounts};
}

/** The items as the API would answer them: line totals, discounts and the general one apportioned */
function itemsOf(cart: Cart, units: Map<string, string | null>, generalDiscount: number) {
  const body = itemsBody(cart.lines);
  const {gross, discounts} = lineAmounts(cart);
  const totals = gross.map((g, i) => g - discounts[i]);
  const itemsTotal = totals.reduce((a, b) => a + b, 0);
  // The last item takes what the rounding left (04 §11.1)
  let left = generalDiscount;
  const apportioned = totals.map((total, i) => {
    const share = i === totals.length - 1 ? left : itemsTotal ? Math.round((generalDiscount * total) / itemsTotal) : 0;
    left -= share;
    return share;
  });
  return body.map((item, i) => {
    const line = cart.lines[i] as CartLine;
    return {
      line: i + 1,
      productId: item.productId,
      description: line.name,
      unitCode: units.get(item.productId) ?? null,
      quantity: Number(item.quantity).toFixed(4),
      unitPrice: fromCents(cents(item.unitPrice)),
      discountPercent: (Number(item.discountPercent) || 0).toFixed(4),
      discountAmount: fromCents(discounts[i]),
      apportionedDiscount: fromCents(apportioned[i]),
      total: fromCents(totals[i]),
    };
  });
}

/** Takes the quantity out of the local balance of the warehouse (it may go below zero, 12 §4.2) */
async function takeStock(tx: Db, productId: string, warehouseId: string, storeId: string, quantity: number, now: Date) {
  const row = await tx.first<{json: string}>('select json from stock_balance where product_id = ? and warehouse_id = ?', [
    productId,
    warehouseId,
  ]);
  const balance: Json = row
    ? (JSON.parse(row.json) as Json)
    : {id: `local-${productId}-${warehouseId}`, productId, warehouseId, storeId, quantity: '0.0000', reserved: '0.0000', averageCost: null};
  const physical = Number(balance.quantity) - quantity;
  const reserved = Number(balance.reserved ?? 0);
  await upsert(tx, 'stock_balance', {
    ...balance,
    quantity: physical.toFixed(4),
    available: (physical - reserved).toFixed(4),
    lastMovementAt: now.toISOString(),
  });
}

// A later page may replace a provisional sale whose reply was lost. Replay only the sales
// pending before the reset that are still local when the last page commits.
export async function restorePendingStock(tx: Db) {
  const ids = await getMeta(tx, 'sync_reset_sales');
  if (!ids) return;
  const rows = await tx.all<{json: string}>(`select json from sales_order
    where id in (select value from json_each(?))
      and id in (select entity_id from outbox where kind = 'sales_order' and status <> 'sent')
      and json_extract(json, '$.provisional') = 1`, [ids]);
  for (const row of rows) {
    const sale = JSON.parse(row.json) as SalesOrder & {offlineAt: string};
    if (!sale.warehouseId) continue;
    const warehouse = await read<Json>(tx, 'warehouse', sale.warehouseId);
    if (!warehouse || warehouse.storeId !== sale.storeId) continue;
    for (const item of sale.items ?? []) {
      const product = await read<Json>(tx, 'product', item.productId);
      if (!product || product.controlsStock === false) continue;
      await takeStock(tx, item.productId, sale.warehouseId, sale.storeId, Number(item.quantity), new Date(sale.offlineAt));
    }
  }
  await tx.run("delete from meta where key = 'sync_reset_sales'");
}

/**
 * Writes the sale made here, its outbox item and the balance taken: one transaction. Answers the
 * sale as kept (the provisional code).
 */
export async function recordSale(db: Db, engine: SyncEngine, sale: OfflineSale): Promise<SalesOrder> {
  const {cart, storeId, now} = sale;
  const signed = sale.signed;
  const payments = signed ? sale.payments.map(p => ({...p, id: p.id ?? uuid7(now.getTime(), signed.random)})) : sale.payments;
  const totals = cartTotals(cart);
  const itemsDiscount = lineAmounts(cart).discounts.reduce((a, b) => a + b, 0);
  const generalDiscount = totals.discount - itemsDiscount;
  const paid = sale.payments.reduce((sum, p) => sum + cents(p.amount), 0);
  const change = sale.payments.reduce(
    (sum, p) => sum + (p.receivedAmount ? Math.max(0, cents(p.receivedAmount) - cents(p.amount)) : 0),
    0,
  );
  if (paid !== totals.total) throw new Error('payments do not add up to the total');
  return db.transaction(async (tx) => {
    const scheduled = payments.find(p => p.schedule);
    const day = scheduled ? issueDay(now) : now.toISOString().slice(0, 10);
    const conditions = scheduled ? await checkSchedule(tx, payments, day) : null;
    if (scheduled && (!conditions || !cart.customer?.id || !!sale.nfce !== !!signed || sale.contingency))
      throw new TerminalError('Confira a condição, o cliente e os vencimentos antes de gravar.');
    const n = Number((await getMeta(tx, 'sale_sequence')) ?? '0') + 1;
    await setMeta(tx, 'sale_sequence', String(n));
    const warehouseId = await warehouseOf(tx, storeId);
    const products = new Map<string, Json>();
    for (const line of cart.lines) {
      const product = await read<Json>(tx, 'product', line.productId);
      if (product) products.set(line.productId, product);
    }
    const units = new Map<string, string | null>();
    for (const [id, product] of products) {
      const unit = product.unitId ? await read<{code: string}>(tx, 'unit', String(product.unitId)) : null;
      units.set(id, unit?.code ?? null);
    }
    const session = await openSession(tx, storeId, sale.sellerId);
    const offlineAt = now.toISOString();
    const order = {
      id: sale.id,
      number: null,
      code: provisionalCode(sale.deviceNumber, n),
      channel: 'mobile',
      status: 'completed',
      storeId,
      warehouseId,
      sellerId: sale.sellerId,
      cashSessionId: session?.id ?? null,
      customerId: cart.customer?.id ?? null,
      customerName: cart.customer?.name ?? null,
      customerDocument: cart.customer?.document ?? null,
      issueDate: day,
      ...(conditions && {conditions, schedule: scheduled?.schedule, scheduleApplied: true}),
      subtotal: fromCents(totals.subtotal),
      discountPercent: (Number(parseDecimal(cart.discountPercent)) || 0).toFixed(4),
      generalDiscountAmount: fromCents(generalDiscount),
      discountAmount: fromCents(totals.discount),
      freightAmount: '0.00',
      otherAmount: '0.00',
      total: fromCents(totals.total),
      paidAmount: fromCents(paid),
      changeAmount: fromCents(change),
      completedAt: offlineAt,
      offlineAt,
      stockReview: false,
      lateEntry: false,
      items: itemsOf(cart, units, generalDiscount),
      payments,
      // Made here, not sent yet: the receipt says "provisório" (13 §4.1)
      provisional: true,
    };
    await upsert(tx, 'sales_order', order);
    if (warehouseId) {
      for (const item of order.items) {
        if (products.get(item.productId)?.controlsStock === false) continue;
        await takeStock(tx, item.productId, warehouseId, storeId, Number(item.quantity), now);
      }
    }
    await engine.enqueue(
      {
        kind: 'sales_order',
        entityId: sale.id,
        method: 'POST',
        path: '/sales-orders',
        body: {
          id: sale.id,
          channel: 'mobile',
          storeId,
          customerId: order.customerId,
          items: itemsBody(cart.lines),
          discountPercent: order.discountPercent,
          payments,
          ...(conditions && {conditions}),
          complete: true,
          provisionalCode: order.code,
          offlineAt,
        },
      },
      tx,
    );
    if (sale.nfce) {
      const setup = await terminal(tx);
      if (setup || sale.signed) {
        if (!setup || !sale.signed) throw new TerminalError('Atualize o perfil fiscal deste aparelho.');
        const fiscalPayment = settlement(payments, await posMethods(tx), totals.total);
        const print = await localPrint(tx, sale.id, {name: setup.profile.legalName, document: setup.profile.cnpj});
        if (!print) throw new Error('Venda indisponível para impressão.');
        await queueSigned(tx, engine, setup, print, now, sale.signed.random, sale.signed.offline, cart.lines.map(x => x.sku), fiscalPayment);
        return order as unknown as SalesOrder;
      }
      const note = sale.contingency
        ? await issueContingency(tx, {
            saleId: sale.id,
            totalCents: totals.total,
            consumerDocument: cart.customer?.document ?? '',
            issued: now,
            ...sale.contingency,
          })
        : null;
      if (note) await engine.enqueue({kind: NFCE_KIND, entityId: sale.id, method: 'POST', path: nfcePath(sale.id), body: contingencyBody(note)}, tx);
      else await enqueueNfce(engine, sale.id, tx);
    }
    return order as unknown as SalesOrder;
  });
}

/** The heading of the receipts kept from the last one printed online, by store */
interface Heading {
  company: SalesPrint['company'];
  stores: Record<string, SalesPrint['store']>;
}

/** The parts of a receipt printed online (of a sale or a service order) the heading keeps */
export interface PrintedHeading {
  company: SalesPrint['company'];
  store: SalesPrint['store'];
  order: {storeId: string};
}

/** Keeps the company and the store of a receipt printed online, for the receipts made offline */
export async function keepHeading(db: Db, print: PrintedHeading): Promise<void> {
  const text = await getMeta(db, 'receipt_heading');
  const heading: Heading = text ? (JSON.parse(text) as Heading) : {company: print.company, stores: {}};
  heading.company = print.company;
  if (print.order.storeId) heading.stores[print.order.storeId] = print.store;
  await setMeta(db, 'receipt_heading', JSON.stringify(heading));
}

/** The company and the store of the receipts made offline: the kept heading, or what the device knows */
export async function headingOf(
  db: Db,
  storeId: string,
  fallback: CompanyFallback,
): Promise<{company: SalesPrint['company']; store: SalesPrint['store']}> {
  const text = await getMeta(db, 'receipt_heading');
  const heading: Heading | null = text ? (JSON.parse(text) as Heading) : null;
  const store = await read<{name: string}>(db, 'store', storeId);
  return {
    company: heading?.company ?? {name: fallback.name, document: fallback.document, address: null, email: null, phone: null},
    store: heading?.stores[storeId] ?? {name: store?.name ?? '', address: null, document: null, email: null, phone: null, openingHours: null},
  };
}

export interface CompanyFallback {
  name: string;
  document: string;
}

/** The receipt of a sale kept here (not sent yet): the layout of GET /sales-orders/{id}/print */
export async function localPrint(db: Db, id: string, fallback: CompanyFallback): Promise<SalesPrint | null> {
  const saved = await signedPrint(db, id);
  if (saved) return saved;
  const order = await read<SalesOrder & {provisional?: boolean; payments: SalesPayment[]}>(db, 'sales_order', id);
  if (!order) return null;
  const text = await getMeta(db, 'receipt_heading');
  const heading: Heading | null = text ? (JSON.parse(text) as Heading) : null;
  const store = await read<{name: string}>(db, 'store', order.storeId);
  const methods = new Map((await db.all<{id: string; name: string}>('select id, name from payment_method')).map((m) => [m.id, m.name]));
  const customer = order.customerId ? await read<{name: string; document: string | null; email?: string | null; phone?: string | null}>(db, 'partner', order.customerId) : null;
  const print = {
    company: heading?.company ?? {name: fallback.name, document: fallback.document, address: null, email: null, phone: null},
    store: heading?.stores[order.storeId] ?? {name: store?.name ?? '', address: null, document: null, email: null, phone: null, openingHours: null},
    customer: customer
      ? {name: customer.name, document: customer.document ?? null, address: null, email: customer.email ?? null, phone: customer.phone ?? null}
      : order.customerName
        ? {name: order.customerName, document: order.customerDocument ?? null, address: null, email: null, phone: null}
        : null,
    order,
    payments: order.payments.map((payment) => ({
      method: methods.get(payment.paymentMethodId) ?? '',
      amount: payment.amount,
      installments: payment.installments ?? 1,
      receivedAmount: payment.receivedAmount as string,
    })),
    totalInWords: amountInWords(cents(order.total)),
  } as SalesPrint;
  // The NFC-e issued here in contingência: the DANFE
  return withContingency(print, await contingencyNote(db, id));
}
