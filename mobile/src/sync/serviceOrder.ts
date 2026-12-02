/**
 * The service order opened on the phone without connection (13 §4.3), as the desktop's
 * uServiceOrder (12 §4.3): kept in one transaction with its outbox item and its provisional code
 * (M014-OS000007), the customer (one made here waits in the queue before it), the equipments and
 * the answers of the questionnaire (with the text and the type of the question, as the API keeps
 * them). The photos go into the queue after it. Diagnosis, approval, parts, completion and delivery need
 * connection. The receipt of entry of an order not sent yet is made here too.
 */
import type {ServiceOrder, ServiceOrderPrint, ServiceOrderQuestion} from '../api/types';
import type {Db} from '../db/types';
import {getMeta, setMeta} from '../db/schema';
import type {SyncEngine} from './engine';
import {read, upsert} from './mirror';
import {headingOf, type CompanyFallback} from './sale';

export function provisionalOrderCode(device: number, n: number): string {
  return `M${String(device).padStart(3, '0')}-OS${String(n).padStart(6, '0')}`;
}

/** The body of POST /service-orders as the screen makes it (shared/serviceOrder.ts newOrderBody) */
export interface OrderBody {
  customerId: string | null;
  contactPhone: string | null;
  storeId: string;
  priority: string;
  serviceLocation: string;
  promisedAt: string | null;
  technicianId: string | null;
  reportedIssue: string;
  equipments: Record<string, string | null>[];
  items: unknown[];
  /** The answers given (blank ones left out), in the order of the questionnaire */
  answers?: {questionId: string; answer: string}[];
}

type Snapshot = Pick<ServiceOrderQuestion, 'id' | 'question' | 'answerType'>;

export interface OfflineOrder {
  id: string;
  body: OrderBody;
  /** Who opens it (the attendant) */
  userId: string;
  deviceNumber: number;
  now: Date;
  /** The questions the wizard asked; a question not among them is read from the mirror */
  questions?: Snapshot[];
}

/** The answers of the order as the API answers them: the question and its type kept, the lines in order */
async function localAnswers(db: Db, orderId: string, body: OrderBody, questions: Snapshot[]) {
  const answers = [];
  for (const given of body.answers ?? []) {
    const question = questions.find((q) => q.id === given.questionId) ?? (await read<Snapshot>(db, 'service_order_question', given.questionId));
    answers.push({
      id: `${orderId}-answer-${answers.length + 1}`,
      line: answers.length + 1,
      questionId: given.questionId,
      question: question?.question ?? '',
      answerType: question?.answerType ?? 'text',
      answer: given.answer,
    });
  }
  return answers;
}

export async function recordServiceOrder(db: Db, engine: SyncEngine, input: OfflineOrder): Promise<ServiceOrder> {
  const {body, now} = input;
  const offlineAt = now.toISOString();
  return db.transaction(async (tx) => {
    const n = Number((await getMeta(tx, 'order_sequence')) ?? '0') + 1;
    await setMeta(tx, 'order_sequence', String(n));
    const answers = await localAnswers(tx, input.id, body, input.questions ?? []);
    const order = {
      ...body,
      id: input.id,
      number: null,
      code: provisionalOrderCode(input.deviceNumber, n),
      status: 'open',
      attendantId: input.userId,
      openedAt: offlineAt,
      offlineAt,
      equipments: body.equipments.map((equipment, i) => ({...equipment, id: `${input.id}-${i + 1}`})),
      items: [],
      answers,
      payments: [],
      history: [],
      subtotalProducts: '0.00',
      subtotalServices: '0.00',
      discountAmount: '0.00',
      otherAmount: '0.00',
      total: '0.00',
      paidAmount: '0.00',
      overdue: false,
      warrantyDays: 90,
      warrantyUntil: null,
      approvalStatus: null,
      // Made here, not sent yet: actions wait, the receipt says "provisório" (13 §4.3)
      provisional: true,
    };
    await upsert(tx, 'service_order', order);
    await engine.enqueue(
      {kind: 'service_order', entityId: input.id, method: 'POST', path: '/service-orders', body: {...body, id: input.id, offlineAt}},
      tx,
    );
    return order as unknown as ServiceOrder;
  });
}

/** The receipt of entry of an order kept here: the layout of GET /service-orders/{id}/print */
export async function localOrderPrint(db: Db, id: string, fallback: CompanyFallback): Promise<ServiceOrderPrint | null> {
  const order = await read<ServiceOrder>(db, 'service_order', id);
  if (!order) return null;
  const {company, store} = await headingOf(db, order.storeId, fallback);
  const customer = order.customerId
    ? await read<{name: string; document: string | null; email?: string | null; mobile?: string | null; phone?: string | null}>(
        db,
        'partner',
        order.customerId,
      )
    : null;
  return {
    company,
    store,
    customer: {
      name: customer?.name ?? order.contactName ?? '',
      document: customer?.document ?? null,
      address: null,
      email: customer?.email ?? null,
      phone: customer?.mobile ?? customer?.phone ?? order.contactPhone ?? '',
    },
    order,
    totalInWords: 'zero reais',
  } as ServiceOrderPrint;
}
