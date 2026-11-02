/**
 * The board of the service orders (/service-orders/board, 06 §8.2): a column per active status
 * (kanban.tsx of the template, dnd-kit). Dropping a card moves it: POST /status, or the approval
 * and completion dialogs; an invalid move puts the card back with a toast.
 */
import { useEffect, useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { CalendarClock, LayoutList, Plus, RefreshCw } from 'lucide-react';
import { Link, useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { type BoardCard, type BoardColumn, BOARD_STATUSES, moveAction, PRIORITY_LABEL, PRIORITY_TONE, type ServiceOrderStatus, STATUS_LABEL } from '@/api/service-orders';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { formatDateTime, formatMoney } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Kanban, KanbanBoard, KanbanColumn, KanbanColumnContent, KanbanItem, KanbanItemHandle, KanbanOverlay, type KanbanMoveEvent } from '@/components/ui/kanban';
import { Skeleton } from '@/components/ui/skeleton';
import { useUserNames } from '@/components/erp/audit-timeline';
import { UserAvatar } from '@/components/erp/user-avatar';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';
import { ApprovalDialog, CompleteDialog } from './service-order-dialogs';

type Columns = Record<string, BoardCard[]>;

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
        <button type="button" className="text-sm font-semibold text-mono hover:text-primary" onClick={onOpen} onPointerDown={(event) => event.stopPropagation()}>
          {card.code}
        </button>
        <span className={cn('rounded px-1.5 py-0.5 text-[11px] font-medium', PRIORITY_TONE[card.priority])}>{PRIORITY_LABEL[card.priority]}</span>
      </div>
      <div className="mt-1 truncate text-sm text-secondary-foreground">{card.customerName ?? '—'}</div>
      <div className="mt-3 flex items-center justify-between gap-2 text-xs">
        {card.promisedAt ? (
          <span className={cn('flex items-center gap-1', card.overdue ? 'font-medium text-red-600' : 'text-muted-foreground')} title="Prometida para">
            <CalendarClock className="size-3.5" /> {formatDateTime(card.promisedAt)}
          </span>
        ) : (
          <span className="text-muted-foreground">Sem prazo</span>
        )}
        <span className="flex items-center gap-2">
          <span className="font-medium text-mono">{formatMoney(card.total)}</span>
          {technician && <span title={technician}><UserAvatar user={{ name: technician, avatarThumbUrl: null }} className="size-6" /></span>}
        </span>
      </div>
    </div>
  );
}

export function BoardPage() {
  const navigate = useNavigate();
  const { can, company } = useAuth();
  const queryClient = useQueryClient();
  const users = useUserNames();
  const key = ['service-orders', company?.id, 'board'];
  const board = useQuery({ queryKey: key, queryFn: ({ signal }) => api.get<BoardColumn[]>('/service-orders/board', undefined, { signal }), refetchInterval: 60_000 });
  const [columns, setColumns] = useState<Columns>({});
  const [approving, setApproving] = useState<BoardCard | null>(null);
  const [completing, setCompleting] = useState<BoardCard | null>(null);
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

  const onMove = ({ activeContainer, activeIndex, overContainer, overIndex }: KanbanMoveEvent) => {
    if (activeContainer === overContainer) return;
    const card = columns[activeContainer][activeIndex];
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
    const rest = columns[activeContainer].filter((_, index) => index !== activeIndex);
    const target = [...columns[overContainer]];
    target.splice(Math.min(overIndex, target.length), 0, { ...card, status: to });
    setColumns({ ...columns, [activeContainer]: rest, [overContainer]: target });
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
    <div className="container-fluid pb-5">
      <PageToolbar
        actions={
          <>
            <Button variant="outline" mode="icon" onClick={() => board.refetch()} aria-label="Atualizar">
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
        <Kanban value={columns} onValueChange={setColumns} getItemValue={(card) => card.id} onMove={can('service_orders.update') ? onMove : undefined}>
          <KanbanBoard className="flex gap-4 overflow-x-auto pb-3">
            {BOARD_STATUSES.map((status) => (
              <KanbanColumn key={status} value={status} className="flex w-72 shrink-0 flex-col rounded-xl bg-muted/70 p-2.5">
                <div className="mb-2 flex items-center justify-between px-1">
                  <h2 className="text-sm font-semibold text-mono">{STATUS_LABEL[status]}</h2>
                  <span className="rounded-full bg-background px-2 py-0.5 text-xs font-medium text-secondary-foreground" data-testid={`count-${status}`}>
                    {counts[status] ?? 0}
                  </span>
                </div>
                <KanbanColumnContent value={status} className="flex min-h-24 flex-col gap-2">
                  {(columns[status] ?? []).map((card) => (
                    <KanbanItem key={card.id} value={card.id} disabled={!can('service_orders.update')}>
                      <KanbanItemHandle cursor={false}>
                        <Card card={card} technician={card.technicianId ? users.get(card.technicianId) : undefined} onOpen={() => open(card)} />
                      </KanbanItemHandle>
                    </KanbanItem>
                  ))}
                  {(columns[status] ?? []).length === 0 && <div className="rounded-lg border border-dashed border-border p-4 text-center text-xs text-muted-foreground">Nenhuma OS</div>}
                </KanbanColumnContent>
              </KanbanColumn>
            ))}
          </KanbanBoard>
          <KanbanOverlay>
            {({ value }) => {
              const card = Object.values(columns).flat().find((item) => item.id === value);
              return card ? <Card card={card} onOpen={() => {}} /> : null;
            }}
          </KanbanOverlay>
        </Kanban>
      )}
      <ApprovalDialog order={approving} onOpenChange={dialogClosed} />
      <CompleteDialog order={completing} onOpenChange={dialogClosed} />
    </div>
  );
}
