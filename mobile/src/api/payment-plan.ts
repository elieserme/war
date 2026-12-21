import type {SalesPayment, ScheduledDue} from './payments';

export interface ScheduleProposal {
  schedule?: ScheduledDue[];
  scheduleWeights?: string[] | null;
}

export function creditIndex(methods: {kind: string}[]) {
  const indices = methods.flatMap((method, index) =>
    ['store_credit', 'bank_slip'].includes(method.kind) ? [index] : []);
  return indices.length === 1 ? indices[0] : -1;
}

// Mirror the API's cumulative, half-up allocation using integer cents and 1/10000 percent.
export function offerSchedule(proposal: ScheduleProposal, amount: string, max: number): ScheduledDue[] | null {
  const {schedule, scheduleWeights: weights} = proposal;
  if (!schedule?.length || schedule.length > max || !/^\d+\.\d{2}$/.test(amount)) return null;
  if (schedule.some(part => !/^\d+\.\d{2}$/.test(part.amount))) return null;
  const cents = BigInt(amount.replace('.', ''));
  const full = schedule.reduce((sum, part) => sum + BigInt(part.amount.replace('.', '')), BigInt(0));
  if (cents <= BigInt(0) || cents > full) return null;
  if (cents === full) return schedule.every(part => Number(part.amount) > 0) ? schedule : null;
  return allocateSchedule(schedule, weights, cents);
}

export function allocateSchedule(schedule: ScheduledDue[], weights: string[] | null | undefined, cents: bigint): ScheduledDue[] | null {
  if (weights?.length !== schedule.length || weights.some(w => !/^\d+\.\d{4}$/.test(w) || Number(w) <= 0)) return null;
  let cumulative = BigInt(0);
  let previous = BigInt(0);
  const result: ScheduledDue[] = [];
  for (const [index, part] of schedule.entries()) {
    cumulative += BigInt(weights[index].replace('.', ''));
    const target = (cents * cumulative + BigInt(500000)) / BigInt(1000000);
    if (target <= previous) return null;
    const digits = (target - previous).toString().padStart(3, '0');
    result.push({...part, amount: digits.slice(0, -2) + '.' + digits.slice(-2)});
    previous = target;
  }
  return cumulative === BigInt(1000000) ? result : null;
}

export function applySchedule(payments: SalesPayment[], index: number, schedule: ScheduledDue[]) {
  return payments.map((payment, i) => i === index ?
    {...payment, firstDueDate: null, installments: schedule.length, schedule} : payment);
}
