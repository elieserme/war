import {allocateSchedule} from '../api/payment-plan';
import type {SalesPayment} from '../api/payments';
import type {Db} from '../db/types';
import {read} from './mirror';

export interface LocalTerm {
  id: string;
  name: string;
  active: boolean;
  installments: {days: number; percent: number}[];
}

export async function localTerms(db: Db) {
  const rows = await db.all<{json: string}>('select json from payment_term where active = 1 order by name, id');
  return rows.map(row => JSON.parse(row.json) as LocalTerm);
}

export function issueDay(now: Date) {
  const parts = new Intl.DateTimeFormat('en-US', {
    timeZone: 'America/Sao_Paulo', year: 'numeric', month: '2-digit', day: '2-digit',
  }).formatToParts(now);
  return ['year', 'month', 'day'].map(key => parts.find(part => part.type === key)?.value).join('-');
}

export function localSchedule(term: LocalTerm, amount: string, max: number, day: string) {
  const parts = term.installments;
  if (!term.active || !Array.isArray(parts) || !parts.length || parts.length > Math.min(max, 120) ||
      !/^\d+\.\d{2}$/.test(amount) || parts.some(part => !part || !Number.isInteger(part.days) ||
        part.days < 0 || part.days > 36500 || !Number.isFinite(part.percent) ||
        part.percent <= 0 || part.percent > 100 || Number(part.percent.toFixed(4)) !== part.percent)) return null;
  const ordered = [...parts].sort((a, b) => a.days - b.days);
  const schedule = ordered.map(part => ({
    name: term.name, paymentTermId: term.id, amount: '',
    dueDate: new Date(Date.parse(day + 'T00:00:00Z') + part.days * 86400000).toISOString().slice(0, 10),
  }));
  return allocateSchedule(schedule, ordered.map(part => part.percent.toFixed(4)), BigInt(amount.replace('.', '')));
}

export async function checkSchedule(db: Db, payments: SalesPayment[], day: string) {
  const planned = payments.filter(p => p.schedule);
  if (!planned.length) return null;
  if (planned.length !== 1) return null;
  for (const other of payments.filter(p => !p.schedule)) {
    const form = await read<{kind: string; active: boolean; availableInPos: boolean}>(db, 'payment_method', other.paymentMethodId);
    if (!form?.active || !form.availableInPos || ['store_credit', 'bank_slip'].includes(form.kind)) return null;
  }
  const payment = planned[0];
  const id = payment.schedule?.[0]?.paymentTermId;
  const term = id && await read<LocalTerm>(db, 'payment_term', id);
  const method = await read<{kind: string; active: boolean; availableInPos: boolean; maxInstallments: number}>(db, 'payment_method', payment.paymentMethodId);
  if (!term || !Array.isArray(term.installments) || !method?.active || !method.availableInPos || !['store_credit', 'bank_slip'].includes(method.kind) ||
      !method.maxInstallments || payment.firstDueDate || payment.installments !== term.installments.length) return null;
  const expected = localSchedule(term, payment.amount, method.maxInstallments, day);
  if (!expected || expected.length !== payment.schedule?.length || !expected.every((p, i) => {
    const row = payment.schedule?.[i];
    return row && row.name === p.name && row.paymentTermId === p.paymentTermId && row.dueDate === p.dueDate && row.amount === p.amount;
  })) return null;
  return {paymentTermId: term.id, deliveryDate: null};
}
