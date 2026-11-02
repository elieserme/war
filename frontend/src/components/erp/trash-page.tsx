/**
 * The trash of a register (06 §8.3): GET /{r}/trash (the delete revisions) and
 * POST /{r}/{id}/restore, which brings the record back with the same id.
 */
import { useMemo } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { ColumnDef } from '@tanstack/react-table';
import { ArchiveRestore, ArrowLeft } from 'lucide-react';
import { Link } from 'react-router-dom';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { formatDateTime } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { DataGridColumnHeader } from '@/components/ui/data-grid-column-header';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';
import { Revision, useUserNames } from './audit-timeline';
import { DataTable } from './data-table';

interface TrashPageProps<T> {
  /** "/partners" */
  resource: string;
  title: string;
  backTo: string;
  /** The name and a detail of a deleted record. */
  describe: (data: T) => { name: string; detail?: string };
}

export function TrashPage<T extends { id: string }>({ resource, title, backTo, describe }: TrashPageProps<T>) {
  const queryClient = useQueryClient();
  const names = useUserNames();
  const { can } = useAuth();
  const key = resource.replace(/^\//, '');
  const permission = `${key.replace(/-/g, '_').replace(/^product_categories$/, 'categories')}.trash`;

  const restore = useMutation({
    mutationFn: (id: string) => api.post<T>(`${resource}/${id}/restore`),
    onSuccess: (_data, _id) => {
      toast.success('Registro restaurado.');
      queryClient.invalidateQueries({ queryKey: [key] });
      queryClient.invalidateQueries({ queryKey: [`${key}/trash`] });
    },
    onError: (error) => toast.error(errorMessage(error)),
  });

  const columns = useMemo<ColumnDef<Revision<T>>[]>(
    () => [
      {
        id: 'name',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Registro" />,
        cell: ({ row }) => {
          const { name, detail } = describe(row.original.data);
          return (
            <div className="min-w-0">
              <div className="truncate font-medium text-mono">{name}</div>
              {detail && <div className="truncate text-xs text-muted-foreground">{detail}</div>}
            </div>
          );
        },
        size: 320,
        enableSorting: false,
      },
      {
        id: 'deletedAt',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Excluído em" />,
        cell: ({ row }) => formatDateTime(row.original.timestamp),
        size: 170,
        enableSorting: false,
      },
      {
        id: 'by',
        header: ({ column }) => <DataGridColumnHeader column={column} title="Por" />,
        cell: ({ row }) => (row.original.userId ? (names.get(row.original.userId) ?? '—') : '—'),
        size: 180,
        enableSorting: false,
      },
      {
        id: 'actions',
        header: () => null,
        cell: ({ row }) =>
          can(permission) && (
            <Button
              variant="outline"
              size="sm"
              disabled={restore.isPending}
              onClick={(event) => {
                event.stopPropagation();
                restore.mutate(row.original.data.id);
              }}
            >
              <ArchiveRestore /> Restaurar
            </Button>
          ),
        size: 130,
        enableSorting: false,
      },
    ],
    [describe, names, can, permission, restore],
  );

  return (
    <div className="container pb-5">
      <PageToolbar
        title={title}
        actions={
          <Button asChild variant="outline" size="sm">
            <Link to={backTo}>
              <ArrowLeft /> Voltar
            </Link>
          </Button>
        }
      />
      <DataTable<Revision<T>> resource={`${resource}/trash`} columns={columns} getRowId={(row) => String(row.revision)} searchPlaceholder="Buscar na lixeira" />
    </div>
  );
}
