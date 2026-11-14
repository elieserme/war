/**
 * Service orders (02 §7.4, 04 §11.4): the types of /service-orders, the labels, and what a move
 * on the board means: POST /status for the moves without data, the approval and the
 * completion dialogs for the moves that need them (api/internal/serviceorders transitions).
 */
import { SERVICE_ORDER_STATUS } from '@/shared/labels';
import type { Schema } from './types';

export type ServiceOrderStatus = Schema<'ServiceOrder'>['status'];
export type Priority = Schema<'ServiceOrder'>['priority'];
export type ServiceLocation = Schema<'ServiceOrder'>['serviceLocation'];

export const STATUS_LABEL = SERVICE_ORDER_STATUS as Record<ServiceOrderStatus, string>;

export const PRIORITIES: { value: Priority; label: string }[] = [
  { value: 'low', label: 'Baixa' },
  { value: 'normal', label: 'Normal' },
  { value: 'high', label: 'Alta' },
  { value: 'urgent', label: 'Urgente' },
];
export const PRIORITY_LABEL = Object.fromEntries(PRIORITIES.map((item) => [item.value, item.label])) as Record<Priority, string>;
export const PRIORITY_TONE: Record<Priority, string> = {
  low: 'bg-zinc-500/10 text-zinc-600',
  normal: 'bg-blue-500/10 text-blue-600',
  high: 'bg-amber-500/10 text-amber-700',
  urgent: 'bg-red-500/10 text-red-600',
};

export const LOCATIONS: { value: ServiceLocation; label: string }[] = [
  { value: 'in_store', label: 'Na loja' },
  { value: 'on_site', label: 'No cliente' },
  { value: 'remote', label: 'Remoto' },
];

export const APPROVAL_CHANNELS = [
  { value: 'presencial', label: 'Presencial' },
  { value: 'whatsapp', label: 'WhatsApp' },
  { value: 'telefone', label: 'Telefone' },
  { value: 'email', label: 'E-mail' },
];

/** The columns of the board (GET /service-orders/board), in order. */
export const BOARD_STATUSES: ServiceOrderStatus[] = ['open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts', 'completed'];
/** The statuses whose data can still change (PUT). */
export const EDITABLE: ServiceOrderStatus[] = ['open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts'];

export type ServiceOrderEquipment = Schema<'ServiceOrderEquipment'>;

export type ServiceOrderItem = Schema<'ServiceOrderItem'>;

export type StatusChange = Schema<'ServiceOrderStatusHistory'>;

export type ServiceOrder = Schema<'ServiceOrder'>;

/** A card of the board. */
export type BoardCard = Schema<'ServiceOrderColumn'>['orders'][number];

export type BoardColumn = Schema<'ServiceOrderColumn'>;

export type ServiceOrderPrint = Schema<'ServiceOrderPrint'>;

export type DeliverBody = Schema<'ServiceOrderDeliver'>;

/** POST /status may do (the server's transitions). */
const MOVES: Partial<Record<ServiceOrderStatus, ServiceOrderStatus[]>> = {
  open: ['diagnosing', 'in_progress'],
  diagnosing: ['awaiting_approval', 'in_progress'],
  approved: ['in_progress'],
  in_progress: ['awaiting_parts'],
  awaiting_parts: ['in_progress'],
  completed: ['in_progress'],
};

export type MoveAction =
  | { kind: 'status'; to: ServiceOrderStatus }
  | { kind: 'approval' }
  | { kind: 'complete' }
  | { kind: 'invalid'; message: string };

/**
 * What a card dropped from a column into another does. approvalStatus matters: a rejected
 * quote stays waiting and is completed with what was done (the diagnosis).
 */
export function moveAction(from: ServiceOrderStatus, to: ServiceOrderStatus, approvalStatus?: string | null): MoveAction {
  if (from === to) return { kind: 'invalid', message: '' };
  if (to === 'approved' && from === 'awaiting_approval') return { kind: 'approval' };
  if (to === 'completed' && (from === 'in_progress' || (from === 'awaiting_approval' && approvalStatus === 'rejected'))) return { kind: 'complete' };
  if (MOVES[from]?.includes(to)) return { kind: 'status', to };
  return { kind: 'invalid', message: `A OS não vai de "${STATUS_LABEL[from]}" para "${STATUS_LABEL[to]}".` };
}

/** The next steps of a status, for the buttons of the detail. */
export function nextSteps(order: Pick<ServiceOrder, 'status' | 'approvalStatus'>): MoveAction[] {
  return BOARD_STATUSES.map((to) => moveAction(order.status, to, order.approvalStatus)).filter((action) => action.kind !== 'invalid');
}

/** The label of the button that moves to a status. */
export const MOVE_LABEL: Partial<Record<ServiceOrderStatus, string>> = {
  diagnosing: 'Iniciar diagnóstico',
  awaiting_approval: 'Enviar orçamento',
  in_progress: 'Iniciar execução',
  awaiting_parts: 'Aguardar peças',
};
