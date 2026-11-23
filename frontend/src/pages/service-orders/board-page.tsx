/**
 * The board of the service orders (/service-orders/board, 06 §8.2): a column per active status
 * (dnd-kit). Dropping a card on another column moves it: POST /status, or the approval
 * and completion dialogs; an invalid move puts the card back with a toast.
 */
import { type ReactNode, useEffect, useMemo, useState } from 'react';
import { DndContext, type DragEndEvent, DragOverlay, KeyboardSensor, PointerSensor, useDraggable, useDroppable, useSensor, useSensors } from '@dnd-kit/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { CalendarClock, LayoutList, Plus, RefreshCw } from '@/components/icons';
import { Link, useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { type BoardCard, type BoardColumn, BOARD_STATUSES, moveAction, PRIORITY_LABEL, PRIORITY_TONE, type ServiceOrderStatus, STATUS_LABEL } from '@/api/service-orders';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { useScrolling } from '@/hooks/use-scrolling';
import { formatDateTime, formatMoney } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';
import { useUserNames } from '@/components/erp/audit-timeline';
import { UserAvatar } from '@/components/erp/user-avatar';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { ApprovalDialog, CompleteDialog } from './service-order-dialogs';

/** A card with the column it is in (the API answers the cards by column). */
type Placed = BoardCard & { status: ServiceOrderStatus };

type Columns = Record<string, Placed[]>;

const toColumns = (board: BoardColumn[]): Columns =>
  Object.fromEntries(BOARD_STATUSES.map((status) => [status, (board.find((column) => column.status === status)?.orders ?? []).map((card) => ({ ...card, status }))]));

function Card({ card, technician, onOpen }: { card: BoardCard; technician?: string; onOpen: () => void }) {
  return (
    <div
      className="cursor-grab rounded-lg border border-border bg-background p-3 shadow-xs transition hover:border-primary/60 active:cursor-grabbing"
      onDoubleClick={onOpen}
      onKeyDown={(event) => event.key === 'Enter' && onOpen()}
      aria-label={`${card.code} ${card.customerName ?? ''}`}
    >
      <div className="flex items-center justify-between gap-2">
        <button type="button" className="text-sm font-semibold text-foreground hover:text-primary" onClick={onOpen} onPointerDown={(event) => event.stopPropagation()}>
          {card.code}
        </button>
        <span className={cn('rounded px-1.5 py-0.5 text-[11px] font-medium', PRIORITY_TONE[card.priority])}>{PRIORITY_LABEL[card.priority]}</span>
      </div>
      <div className="mt-1 truncate text-sm text-muted-foreground">{card.customerName ?? '—'}</div>
      <div className="mt-3 flex items-center justify-between gap-2 text-xs">
        {card.promisedAt ? (
          <span className={cn('flex items-center gap-1', card.overdue ? 'font-medium text-red-600' : 'text-muted-foreground')} title="Prometida para">
            <CalendarClock className="size-3.5" /> {formatDateTime(card.promisedAt)}
          </span>
        ) : (
          <span className="text-muted-foreground">Sem prazo</span>
        )}
        <span className="flex items-center gap-2">
          <span className="font-medium text-foreground">{formatMoney(card.total)}</span>
          {technician && <span title={technician}><UserAvatar user={{ name: technician, avatarThumbUrl: null }} className="size-6" /></span>}
        </span>
      </div>
    </div>
  );
}

/** A column of the board: where the cards are dropped. */
function Column({ status, children }: { status: ServiceOrderStatus; children: ReactNode }) {
  const { setNodeRef, isOver } = useDroppable({ id: status });
  return (
    <div ref={setNodeRef} data-slot="board-column" data-status={status} className={cn('flex w-72 shrink-0 flex-col rounded-xl bg-muted/70 p-2.5 transition-colors', isOver && 'bg-muted ring-2 ring-ring/40')}>
      {children}
    </div>
  );
}

/** A card that can be dragged (when the user may move the orders). */
function Draggable({ id, disabled, children }: { id: string; disabled: boolean; children: ReactNode }) {
  const { setNodeRef, attributes, listeners, isDragging } = useDraggable({ id, disabled });
  return (
    <div ref={setNodeRef} data-slot="board-card" {...attributes} {...listeners} className={cn('touch-none outline-none', isDragging && 'opacity-40')}>
      {children}
    </div>
  );
}

export function BoardPage() {
  const navigate = useNavigate();
  // The horizontal scrollbar of the columns shows only while they scroll
  const scrolling = useScrolling();
  const { can, company } = useAuth();
  const queryClient = useQueryClient();
  const users = useUserNames();
  const key = ['service-orders', company?.id, 'board'];
  const board = useQuery({ queryKey: key, queryFn: ({ signal }) => api.get<BoardColumn[]>('/service-orders/board', undefined, { signal }), refetchInterval: 60_000 });
  const [columns, setColumns] = useState<Columns>({});
  const [approving, setApproving] = useState<BoardCard | null>(null);
  const [completing, setCompleting] = useState<BoardCard | null>(null);
  const [dragging, setDragging] = useState<string | null>(null);
  // A click on the code opens the order: the drag starts after 5 px
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 5 } }), useSensor(KeyboardSensor));
  const counts = useMemo(() => Object.fromEntries((board.data ?? []).map((column) => [column.status, column.count])), [board.data]);

  // The server's board, again after each move (a failed move puts the card back)
  useEffect(() => {
    if (board.data) setColumns(toColumns(board.data));
  }, [board.data]);
  const reset = () => board.data && setColumns(toColumns(board.data));

  const move = useMutation({
    mutationFn: ({ id, to }: { id: string; to: ServiceOrderStatus }) => api.post(`/service-orders/${id}/status`, { status: to }),
    onSuccess: (_, { to }) => toast.success(`OS em "${STATUS_LABEL[to]}".`),
    onError: (error) => {
      toast.error(errorMessage(error));
      reset();
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: ['service-orders'] }),
  });

  const onDragEnd = ({ active, over }: DragEndEvent) => {
    setDragging(null);
    if (!over) return;
    const activeContainer = Object.keys(columns).find((status) => columns[status].some((card) => card.id === active.id));
    const overContainer = String(over.id);
    if (!activeContainer || activeContainer === overContainer || !columns[overContainer]) return;
    const card = columns[activeContainer].find((item) => item.id === active.id)!;
    const from = activeContainer as ServiceOrderStatus;
    const to = overContainer as ServiceOrderStatus;
    // A rejected quote is completed from the waiting column; the card does not carry it, the server checks
    const action = moveAction(from, to, from === 'awaiting_approval' && to === 'completed' ? 'rejected' : null);
    if (action.kind === 'invalid') {
      toast.error(action.message);
      return;
    }
    if (action.kind === 'complete' && !can('service_orders.complete')) {
      toast.error('Você não tem permissão para concluir OS.');
      return;
    }
    // The card goes to its new column at once
    const rest = columns[activeContainer].filter((item) => item.id !== card.id);
    setColumns({ ...columns, [activeContainer]: rest, [overContainer]: [{ ...card, status: to }, ...columns[overContainer]] });
    if (action.kind === 'status') move.mutate({ id: card.id, to: action.to });
    else if (action.kind === 'approval') setApproving(card);
    else setCompleting(card);
  };

  const open = (card: BoardCard) => navigate(`/service-orders/${card.id}`);
  const dialogClosed = (open: boolean) => {
    if (!open) {
      setApproving(null);
      setCompleting(null);
      reset();
    }
  };

  return (
    <div>
      <PageToolbar
        actions={
          <>
            <Button size="icon" variant="outline" onClick={() => board.refetch()} aria-label="Atualizar">
              <RefreshCw className={cn(board.isFetching && 'animate-spin')} />
            </Button>
            <Button asChild variant="outline">
              <Link to="/service-orders">
                <LayoutList /> Lista
              </Link>
            </Button>
            {can('service_orders.create') && (
              <Button asChild>
                <Link to="/service-orders/new">
                  <Plus /> Nova OS
                </Link>
              </Button>
            )}
          </>
        }
      />
      {board.isLoading || !Object.keys(columns).length ? (
        <div className="flex gap-4 overflow-hidden">
          {BOARD_STATUSES.map((status) => (
            <Skeleton key={status} className="h-96 w-72 shrink-0" />
          ))}
        </div>
      ) : (
        <DndContext sensors={sensors} onDragStart={({ active }) => setDragging(String(active.id))} onDragCancel={() => setDragging(null)} onDragEnd={onDragEnd}>
          <div className="scrollbar-on-scroll flex gap-4 overflow-x-auto pb-3" {...scrolling}>
            {BOARD_STATUSES.map((status) => (
              <Column key={status} status={status}>
                <div className="mb-2 flex items-center justify-between px-1">
                  <h2 className="text-sm font-semibold text-foreground">{STATUS_LABEL[status]}</h2>
                  <span className="rounded-full bg-background px-2 py-0.5 text-xs font-medium text-muted-foreground" data-testid={`count-${status}`}>
                    {counts[status] ?? 0}
                  </span>
                </div>
                <div className="flex min-h-24 flex-col gap-2">
                  {(columns[status] ?? []).map((card) => (
                    <Draggable key={card.id} id={card.id} disabled={!can('service_orders.update')}>
                      <Card card={card} technician={card.technicianId ? users.get(card.technicianId) : undefined} onOpen={() => open(card)} />
                    </Draggable>
                  ))}
                  {(columns[status] ?? []).length === 0 && <div className="rounded-lg border border-dashed border-border p-4 text-center text-xs text-muted-foreground">Nenhuma OS</div>}
                </div>
              </Column>
            ))}
          </div>
          <DragOverlay>
            {(() => {
              const card = dragging ? Object.values(columns).flat().find((item) => item.id === dragging) : undefined;
              return card ? <Card card={card} onOpen={() => {}} /> : null;
            })()}
          </DragOverlay>
        </DndContext>
      )}
      <ApprovalDialog order={approving} onOpenChange={dialogClosed} />
      <CompleteDialog order={completing} onOpenChange={dialogClosed} />
    </div>
  );
}
