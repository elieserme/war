/**
 * The service orders in the app (07 §10), as the web's api/service-orders.ts and
 * service-order-model.ts: the labels, the next steps of a status (the server's transitions), the
 * new order of the wizard (with the answers of the questionnaire of the company) and the items
 * being edited, with the totals computed like the API.
 */
import type {Priority, Product, ServiceLocation, ServiceOrder, ServiceOrderItem, ServiceOrderQuestion, ServiceOrderStatus} from '../api/types';
import {cents, currentPrice, decimalText, parseDecimal} from './format';
import {isTracked, lotLines, lotsBody, type LotLine, type Tracking} from './lots';

export const STATUS_LABEL: Record<ServiceOrderStatus, string> = {
  open: 'Aberta',
  diagnosing: 'Em diagnóstico',
  awaiting_approval: 'Aguardando aprovação',
  approved: 'Aprovada',
  in_progress: 'Em execução',
  awaiting_parts: 'Aguardando peças',
  completed: 'Concluída',
  delivered: 'Entregue',
  cancelled: 'Cancelada',
};

export const PRIORITY_LABEL: Record<Priority, string> = {low: 'Baixa', normal: 'Normal', high: 'Alta', urgent: 'Urgente'};
export const PRIORITIES = Object.keys(PRIORITY_LABEL) as Priority[];

export const LOCATION_LABEL: Record<ServiceLocation, string> = {in_store: 'Na loja', on_site: 'No cliente', remote: 'Remoto'};
export const LOCATIONS = Object.keys(LOCATION_LABEL) as ServiceLocation[];

export const APPROVAL_CHANNELS = [
  {value: 'presencial', label: 'Presencial'},
  {value: 'whatsapp', label: 'WhatsApp'},
  {value: 'telefone', label: 'Telefone'},
  {value: 'email', label: 'E-mail'},
];

/** The statuses the list filters by (the open ones; the done ones by "Concluídas"). */
export const OPEN_STATUSES: ServiceOrderStatus[] = ['open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts'];
/** The statuses whose data (items, equipments) can still change */
export const EDITABLE = OPEN_STATUSES;

/** The tone of a status chip */
export const STATUS_TONE: Record<ServiceOrderStatus, 'info' | 'warning' | 'success' | 'danger' | 'gray'> = {
  open: 'info',
  diagnosing: 'info',
  awaiting_approval: 'warning',
  approved: 'success',
  in_progress: 'info',
  awaiting_parts: 'warning',
  completed: 'success',
  delivered: 'gray',
  cancelled: 'danger',
};

/** POST /status may do (the server's transitions, cancel apart) */
const MOVES: Partial<Record<ServiceOrderStatus, ServiceOrderStatus[]>> = {
  open: ['diagnosing', 'in_progress'],
  diagnosing: ['awaiting_approval', 'in_progress'],
  approved: ['in_progress'],
  in_progress: ['awaiting_parts'],
  awaiting_parts: ['in_progress'],
  completed: ['in_progress'],
};

export const MOVE_LABEL: Partial<Record<ServiceOrderStatus, string>> = {
  diagnosing: 'Iniciar diagnóstico',
  awaiting_approval: 'Enviar para aprovação',
  in_progress: 'Iniciar serviço',
  awaiting_parts: 'Aguardando peça',
};

export type Step = {kind: 'status'; to: ServiceOrderStatus; label: string} | {kind: 'approval'} | {kind: 'complete'} | {kind: 'deliver'};

/** The actions of the detail for the status of now (07 §10.3 and §10.4). */
export function nextSteps(order: Pick<ServiceOrder, 'status' | 'approvalStatus'>): Step[] {
  const steps: Step[] = (MOVES[order.status] ?? []).map((to) => ({
    kind: 'status' as const,
    to,
    label: order.status === 'awaiting_parts' && to === 'in_progress' ? 'Retomar' : order.status === 'completed' ? 'Reabrir' : (MOVE_LABEL[to] ?? to),
  }));
  if (order.status === 'awaiting_approval' && order.approvalStatus !== 'rejected') steps.push({kind: 'approval'});
  if (order.status === 'in_progress' || (order.status === 'awaiting_approval' && order.approvalStatus === 'rejected')) steps.push({kind: 'complete'});
  if (order.status === 'completed') steps.push({kind: 'deliver'});
  return steps;
}

/** A line of the items being edited (pt-BR text) */
export interface ItemLine {
  key: string;
  id?: string | null;
  productId: string;
  kind: 'product' | 'service';
  name: string;
  quantity: string;
  unitPrice: string;
  discount: string;
  /** The tracking of the part; unknown on a line read from the order until its product is (04 §6.3) */
  tracking?: Tracking;
  /** The lots or serial numbers of the part */
  lots?: LotLine[];
  /** The part already left the stock: its lots do not change */
  stockApplied?: boolean;
}

let sequence = 0;
const newKey = () => `item-${Date.now()}-${++sequence}`;

export const itemLines = (items: ServiceOrderItem[]): ItemLine[] =>
  items.map((item) => ({
    key: item.id,
    id: item.id,
    productId: item.productId,
    kind: item.kind,
    name: item.description,
    quantity: decimalText(String(Number(item.quantity))),
    unitPrice: decimalText(item.unitPrice),
    discount: Number(item.discountAmount) ? decimalText(item.discountAmount) : '',
    lots: lotLines(item.lots),
    stockApplied: item.stockApplied,
  }));

/** A part or a service: one more in its line, or a new line at the price of now. */
export function addItem(
  lines: ItemLine[],
  product: Pick<Product, 'id' | 'name' | 'kind' | 'salePrice' | 'promoPrice' | 'promoStartsAt' | 'promoEndsAt'> & {tracking?: Tracking | null},
): ItemLine[] {
  const index = lines.findIndex((line) => line.productId === product.id);
  if (index >= 0) {
    return lines.map((line, i) => (i === index ? {...line, quantity: decimalText(String((Number(parseDecimal(line.quantity)) || 0) + 1))} : line));
  }
  return [
    ...lines,
    {
      key: newKey(),
      productId: product.id,
      kind: product.kind,
      name: product.name,
      quantity: '1',
      unitPrice: decimalText(currentPrice(product).price),
      discount: '',
      ...(product.kind === 'product' && isTracked(product.tracking) ? {tracking: product.tracking, lots: []} : {}),
    },
  ];
}

/**
 * The items as PUT /service-orders/{id}/items takes them (an item kept keeps its id), with the lots
 * of a part (optional until the order is completed, 04 §6.3).
 */
export const itemsBody = (lines: ItemLine[]) =>
  lines.map((line) => {
    const lots = line.kind === 'product' ? lotsBody(line.lots, line.tracking === 'serial' ? 'serial' : 'lot') : [];
    return {
      ...(line.id ? {id: line.id} : {}),
      productId: line.productId,
      quantity: parseDecimal(line.quantity) ?? '0',
      unitPrice: parseDecimal(line.unitPrice) ?? '0',
      discountAmount: parseDecimal(line.discount) ?? '0',
      ...(lots.length ? {lots} : {}),
    };
  });

/** The totals of the items in cents: products, services and both (the API's rule). */
export function itemTotals(lines: ItemLine[]) {
  let products = 0;
  let services = 0;
  for (const line of lines) {
    const quantity = Number(parseDecimal(line.quantity)) || 0;
    const total = Math.round(Number((quantity * cents(parseDecimal(line.unitPrice))).toPrecision(15))) - cents(parseDecimal(line.discount));
    if (line.kind === 'service') services += total;
    else products += total;
  }
  return {products, services, total: products + services};
}

/** An equipment of the wizard (07 §10.2.2) */
export interface EquipmentDraft {
  key: string;
  equipmentType: string;
  brand: string;
  model: string;
  serialNumber: string;
  imei: string;
  accessories: string;
  condition: string;
  passwordHint: string;
}

export const emptyEquipment = (): EquipmentDraft => ({
  key: newKey(),
  equipmentType: '',
  brand: '',
  model: '',
  serialNumber: '',
  imei: '',
  accessories: '',
  condition: '',
  passwordHint: '',
});

/** A photo of the device (expo-image-picker) */
export interface LocalPhoto {
  /** Unique in the wizard, even when the same file is picked twice */
  key: string;
  uri: string;
  width?: number;
  height?: number;
}

/** The new order of the wizard */
export interface NewOrder {
  customer: {id: string; name: string} | null;
  contactPhone: string;
  equipments: EquipmentDraft[];
  reportedIssue: string;
  /** The photos taken, to send after the order exists */
  photos: LocalPhoto[];
  /** The answers of the questionnaire by the id of the question (a yes_no as Sim or Não) */
  answers: Record<string, string>;
  technicianId: string | null;
  priority: Priority;
  /** LocalDate typed as dd/mm/aaaa */
  promisedAt: string;
  serviceLocation: ServiceLocation;
}

export const emptyNewOrder = (): NewOrder => ({
  customer: null,
  contactPhone: '',
  equipments: [emptyEquipment()],
  reportedIssue: '',
  photos: [],
  answers: {},
  technicianId: null,
  priority: 'normal',
  promisedAt: '',
  serviceLocation: 'in_store',
});

const text = (value: string) => (value.trim() ? value.trim() : null);

/** The answers of a yes_no question, as the API keeps them */
export const YES = 'Sim';
export const NO = 'Não';

/** The questions of the questionnaire as the wizard asks them: the active ones, by position (then id, as the API) */
export function activeQuestions<Q extends Pick<ServiceOrderQuestion, 'id' | 'active' | 'position'>>(questions: Q[]): Q[] {
  return questions
    .filter((question) => question.active)
    .sort((a, b) => a.position - b.position || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
}

type Asked = Pick<ServiceOrderQuestion, 'id' | 'question' | 'answerType' | 'options' | 'required'>;

/** An answer as sent: trimmed; a yes_no in its words (Sim or Não); blank, '' */
function answerOf(question: Asked, given: string | undefined): string {
  const answer = (given ?? '').trim();
  if (question.answerType !== 'yes_no' || !answer) return answer;
  const word = answer.toLowerCase();
  if (['sim', 's', 'yes', 'y', 'true'].includes(word)) return YES;
  if (['não', 'nao', 'n', 'no', 'false'].includes(word)) return NO;
  return answer;
}

/** The answers of the body: only the questions asked and answered, in the order of the questionnaire */
export function answersBody(questions: Asked[], answers: Record<string, string>): {questionId: string; answer: string}[] {
  return questions
    .map((question) => ({questionId: question.id, answer: answerOf(question, answers[question.id])}))
    .filter((answer) => answer.answer !== '');
}

/** The first required question without an answer (the wizard stops on it), else null */
export function missingAnswer<Q extends Asked>(questions: Q[], answers: Record<string, string>): Q | null {
  return questions.find((question) => question.required && !answerOf(question, answers[question.id])) ?? null;
}

/**
 * The message of a 422 of the API on the answers ("answers" or "answers[i].answer"), with the
 * question of the answer refused when it is known; null when the error is of another field.
 */
export function answersError(
  errors: Record<string, string[]> | undefined,
  sent: {questionId: string}[],
  questions: Pick<ServiceOrderQuestion, 'id' | 'question'>[],
): string | null {
  for (const [field, messages] of Object.entries(errors ?? {})) {
    const match = /^answers(?:\[(\d+)\])?(?:\.|$)/.exec(field);
    if (!match) continue;
    const message = messages[0] ?? 'Confira as respostas do questionário.';
    const index = match[1] === undefined ? -1 : Number(match[1]);
    const question = index >= 0 ? questions.find((q) => q.id === sent[index]?.questionId) : undefined;
    return question ? `${question.question}: ${message}` : message;
  }
  return null;
}

/**
 * The body of POST /service-orders. The promised day ends the day: 18:00 in the zone of the
 * device. The answers are the ones of the questions asked (the active ones of the company).
 */
export function newOrderBody(order: NewOrder, storeId: string, promisedDay: string | null, questions: Asked[] = []) {
  return {
    customerId: order.customer?.id ?? null,
    contactPhone: order.contactPhone.replace(/[^0-9]/g, '') || null,
    storeId,
    priority: order.priority,
    serviceLocation: order.serviceLocation,
    promisedAt: promisedDay ? new Date(`${promisedDay}T18:00:00`).toISOString() : null,
    technicianId: order.technicianId,
    reportedIssue: order.reportedIssue.trim(),
    equipments: order.equipments
      .filter((equipment) => equipment.equipmentType.trim())
      .map(({key: _key, ...equipment}) => Object.fromEntries(Object.entries(equipment).map(([name, value]) => [name, text(value)]))),
    items: [],
    answers: answersBody(questions, order.answers),
  };
}

/** The equipments of an order in one line: "Notebook Dell Inspiron · SN 123" */
export function equipmentSummary(order: Pick<ServiceOrder, 'equipments'>): string {
  const first = order.equipments[0];
  if (!first) return '';
  const name = [first.equipmentType, first.brand, first.model].filter(Boolean).join(' ');
  const serial = first.serialNumber ? ` · SN ${first.serialNumber}` : first.imei ? ` · IMEI ${first.imei}` : '';
  const more = order.equipments.length > 1 ? ` (+${order.equipments.length - 1})` : '';
  return name + serial + more;
}
