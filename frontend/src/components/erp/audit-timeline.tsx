/**
 * The history of a record (06 §8.3: the Histórico tab): GET /{r}/{id}/revisions, the newest
 * first, with who did it and the fields that changed from the revision before.
 */
import { useQuery } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { ChevronDown, History, Pencil, Plus, Trash2 } from '@/components/icons';
import { api } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { formatDateTime } from '@/shared/format';
import { Skeleton } from '@/components/ui/skeleton';
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible';
import { cn } from '@/lib/utils';
import { STALE } from '@/providers/query-provider';

export interface Revision<T = Record<string, unknown>> {
  revision: number;
  timestamp: string;
  userId: string | null;
  type: 'create' | 'update' | 'delete';
  data: T;
}

interface Member {
  user: { id: string; name: string };
}

/** The names of the users of the company (with users.read), for "who did it". */
export function useUserNames(): Map<string, string> {
  const { can, company } = useAuth();
  const query = useQuery({
    queryKey: ['users', company?.id, 'names'],
    queryFn: ({ signal }) => api.page<Member>('/users', { page: 0, size: 500 }, signal),
    enabled: can('users.read'),
    staleTime: STALE.register,
  });
  // The same Map while the users are the same: a useMemo that depends on it is not undone
  return useMemo(() => new Map((query.data?.rows ?? []).map((member) => [member.user.id, member.user.name])), [query.data]);
}

const TYPES = {
  create: { icon: Plus, label: 'Criado', tone: 'bg-green-500/10 text-green-600' },
  update: { icon: Pencil, label: 'Alterado', tone: 'bg-blue-500/10 text-blue-600' },
  delete: { icon: Trash2, label: 'Excluído', tone: 'bg-red-500/10 text-red-600' },
} as const;

const same = (a: unknown, b: unknown) => JSON.stringify(a ?? null) === JSON.stringify(b ?? null);

/** The fields whose value changed (labels known only; the others are summed up). */
export function changedFields(before: Record<string, unknown> | undefined, after: Record<string, unknown>, labels: Record<string, string>): string[] {
  if (!before) return [];
  const keys = new Set([...Object.keys(before), ...Object.keys(after)]);
  const out: string[] = [];
  let others = 0;
  for (const key of keys) {
    if (key === 'id' || same(before[key], after[key])) continue;
    if (labels[key]) out.push(labels[key]);
    else others += 1;
  }
  if (others) out.push(others === 1 ? 'outro campo' : `${others} outros campos`);
  return out;
}

export function AuditTimeline({ resource, id, labels = {} }: { resource: string; id: string; labels?: Record<string, string> }) {
  const names = useUserNames();
  const query = useQuery({
    queryKey: [resource.replace(/^\//, ''), 'revisions', id],
    queryFn: ({ signal }) => api.get<Revision[]>(`${resource}/${id}/revisions`, undefined, { signal }),
  });

  if (query.isLoading) return <Skeleton className="h-40 w-full" />;
  if (query.isError) return <p className="py-6 text-center text-sm text-muted-foreground">Não foi possível carregar o histórico.</p>;
  const revisions = query.data ?? [];
  if (!revisions.length) {
    return (
      <div className="flex flex-col items-center gap-2 py-10 text-sm text-muted-foreground">
        <History className="size-8" /> Sem histórico.
      </div>
    );
  }

  const ordered = [...revisions].sort((a, b) => a.revision - b.revision);
  const items = ordered.map((revision, index) => ({ revision, changes: revision.type === 'update' ? changedFields(ordered[index - 1]?.data, revision.data, labels) : [] })).reverse();

  return (
    <ol className="relative space-y-5 ps-1">
      {items.map(({ revision, changes }, index) => {
        const type = TYPES[revision.type] ?? TYPES.update;
        return (
          <li key={revision.revision} className="relative flex gap-3">
            {index < items.length - 1 && <span aria-hidden className="absolute start-4 top-9 bottom-[-1.25rem] w-px bg-border" />}
            <span className={`flex size-8 shrink-0 items-center justify-center rounded-full ${type.tone}`}>
              <type.icon className="size-4" />
            </span>
            <div className="min-w-0 pt-1">
              <div className="text-sm text-foreground">
                <span className="font-medium">{type.label}</span>
                {revision.userId && <span className="text-muted-foreground"> por {names.get(revision.userId) ?? 'um usuário'}</span>}
              </div>
              <div className="text-xs text-muted-foreground">{formatDateTime(revision.timestamp)}</div>
              {changes.length > 0 && <div className="mt-1 text-xs text-muted-foreground">{changes.join(', ')}</div>}
            </div>
          </li>
        );
      })}
    </ol>
  );
}

/**
 * The Histórico of a screen without tabs (a transfer, a count, a register in its dialog): closed
 * until asked, so the revisions are only loaded when someone wants them.
 */
export function HistorySection({ resource, id, labels, className }: { resource: string; id: string; labels?: Record<string, string>; className?: string }) {
  const [open, setOpen] = useState(false);
  return (
    <Collapsible open={open} onOpenChange={setOpen} className={cn('rounded-lg border', className)}>
      <CollapsibleTrigger className="flex w-full items-center justify-between gap-2 px-4 py-3 text-sm font-medium text-foreground hover:bg-muted/50">
        <span className="flex items-center gap-2">
          <History className="size-4 text-muted-foreground" /> Histórico
        </span>
        <ChevronDown className={cn('size-4 text-muted-foreground transition-transform', open && 'rotate-180')} />
      </CollapsibleTrigger>
      <CollapsibleContent className="max-h-96 overflow-y-auto border-t px-4 py-3">{open && <AuditTimeline resource={resource} id={id} labels={labels} />}</CollapsibleContent>
    </Collapsible>
  );
}
