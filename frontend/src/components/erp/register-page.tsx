/**
 * A register edited in a dialog (06 §5): the list of a resource with new, edit and delete, and
 * the link to its trash. Each register gives its columns, its form (zod schema, defaults, the
 * fields) and the body of POST/PUT; this keeps the list, the dialog, the 422 shown in the form,
 * the delete with its confirmation and the permissions ({permission}.create/update/delete/trash).
 */
import { ReactNode, useCallback, useMemo, useState } from 'react';
import { api } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@/components/erp/data-table/table';
import { LoaderCircle, Plus, Trash, Trash2 } from '@/components/icons';
import {
  DefaultValues,
  FieldValues,
  useForm,
  UseFormReturn,
} from 'react-hook-form';
import { Link } from 'react-router-dom';
import { toast } from 'sonner';
import { z } from 'zod';
import { applyApiErrors } from '@/lib/forms';
import { cn } from '@/lib/utils';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Form } from '@/components/ui/form';
import { HistorySection } from '@/components/erp/audit-timeline';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { DataTable } from '@/components/erp/data-table';
import { FormAlert } from '@/components/erp/form-alert';

export interface RegisterPageProps<
  T extends { id: string },
  V extends FieldValues,
> {
  /** "/units" */
  resource: string;
  /** false: the resource has no /revisions (no Histórico when editing). */
  history?: boolean;
  /** The prefix of the permissions: "units" (units.create, units.update...). */
  permission: string;
  /** The route of the trash ("/registry/units/trash"); none: no trash button. */
  trashPath?: string;
  /** The permission of the trash, when it is not {permission}.trash. */
  trashPermission?: string;
  /** "Nova unidade" */
  newLabel: string;
  /** Titles of the dialog: "Nova unidade" / "Editar unidade". */
  titles: { create: string; edit: string };
  /** What the dialog explains under its title. */
  dialogDescription?: string;
  /** "A unidade" (… vai para a lixeira). */
  article: string;
  /** The toast after saving: "Unidade criada." / "Unidade atualizada." */
  saved: { created: string; updated: string };
  columns: ColumnDef<T>[];
  defaultSort?: string;
  /** false: the resource has no ?q= */
  search?: boolean;
  searchPlaceholder?: string;
  schema: z.ZodType<V, V>;
  defaults: (row: T | null) => DefaultValues<V>;
  body: (values: V, row: T | null) => unknown;
  /** The fields of the dialog. */
  fields: (form: UseFormReturn<V>, row: T | null) => ReactNode;
  dialogClassName?: string;
  /** The name of a row, for the delete confirmation. */
  nameOf: (row: T) => string;
  /** No delete for this row (a system record). */
  locked?: (row: T) => boolean;
  /** Under the list. */
  footer?: ReactNode;
  /** More filters of the API. */
  baseFilters?: Record<string, string | string[]>;
  toolbar?: ReactNode;
  /** A dialog of its own: called on the row (and with null on new) instead of the built-in one. */
  onOpen?: (row: T | null) => void;
}

/** "Ativo"/"Inativo" or "Ativa"/"Inativa". */
export function ActiveBadge({
  active,
  feminine = false,
}: {
  active: boolean;
  feminine?: boolean;
}) {
  return (
    <Badge variant={active ? 'success' : 'secondary'}>
      {active
        ? feminine
          ? 'Ativa'
          : 'Ativo'
        : feminine
          ? 'Inativa'
          : 'Inativo'}
    </Badge>
  );
}

function RegisterDialog<T extends { id: string }, V extends FieldValues>({
  props,
  row,
  onClose,
}: {
  props: RegisterPageProps<T, V>;
  row: T | null;
  onClose: () => void;
}) {
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const form = useForm<V>({
    resolver: zodResolver(props.schema),
    defaultValues: props.defaults(row),
  });
  const key = props.resource.replace(/^\//, '');
  const save = useMutation({
    mutationFn: (values: V) => {
      const body = props.body(values, row);
      return row
        ? api.put(`${props.resource}/${row.id}`, {
            ...(body as object),
            id: row.id,
          })
        : api.post(props.resource, body);
    },
    onSuccess: () => {
      toast.success(row ? props.saved.updated : props.saved.created);
      queryClient.invalidateQueries({ queryKey: [key] });
      onClose();
    },
    onError: (e) => setError(applyApiErrors(form, e)),
  });
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className={cn('sm:max-w-md', props.dialogClassName)}>
        <Form {...form}>
          <form
            onSubmit={form.handleSubmit(
              (values) => (setError(null), save.mutate(values)),
            )}
            noValidate
          >
            <DialogHeader>
              <DialogTitle>
                {row ? props.titles.edit : props.titles.create}
              </DialogTitle>
              {props.dialogDescription && (
                <DialogDescription>{props.dialogDescription}</DialogDescription>
              )}
            </DialogHeader>
            <div className="space-y-4 py-4">
              <FormAlert message={error} onClose={() => setError(null)} />
              {props.fields(form, row)}
              {row && props.history !== false && <HistorySection resource={props.resource} id={row.id} />}
            </div>
            <DialogFooter>
              <Button type="button" variant="outline" onClick={onClose}>
                Voltar
              </Button>
              <Button type="submit" disabled={save.isPending}>
                {save.isPending && <LoaderCircle className="animate-spin" />}{' '}
                Salvar
              </Button>
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
}

export function RegisterPage<T extends { id: string }, V extends FieldValues>(
  props: RegisterPageProps<T, V>,
) {
  const { can } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const [editing, setEditing] = useState<T | null | undefined>(undefined);
  const { resource, permission, article, nameOf, locked } = props;
  const key = resource.replace(/^\//, '');
  const remove = useCallback(
    (row: T) =>
      confirm({
        title: `Excluir ${nameOf(row)}?`,
        description: `${article} vai para a lixeira e pode ser restaurad${article.startsWith('A') ? 'a' : 'o'}.`,
        confirmLabel: 'Excluir',
        destructive: true,
        action: async () => {
          await api.delete(`${resource}/${row.id}`);
          queryClient.invalidateQueries({ queryKey: [key] });
          toast.success('Excluído. Está na lixeira.');
        },
      }),
    [confirm, queryClient, resource, key, article, nameOf],
  );
  const canDelete = can(`${permission}.delete`);
  const columns = useMemo<ColumnDef<T>[]>(
    () => [
      ...props.columns,
      {
        id: 'actions',
        header: () => null,
        cell: ({ row }) =>
          canDelete &&
          !locked?.(row.original) && (
            <Button
              variant="ghost"
              size="icon-sm"
              aria-label={`Excluir ${nameOf(row.original)}`}
              onClick={(event) => {
                event.stopPropagation();
                remove(row.original);
              }}
            >
              <Trash2 />
            </Button>
          ),
        size: 60,
        meta: { cellClassName: 'text-end' },
      },
    ],
    [props.columns, canDelete, locked, nameOf, remove],
  );
  return (
    <div>
      <PageToolbar
        actions={
          <>
            {props.trashPath &&
              can(props.trashPermission ?? `${permission}.trash`) && (
                <Button variant="outline" asChild>
                  <Link to={props.trashPath}>
                    <Trash /> Lixeira
                  </Link>
                </Button>
              )}
            {can(`${permission}.create`) && (
              <Button
                onClick={() =>
                  props.onOpen ? props.onOpen(null) : setEditing(null)
                }
              >
                <Plus /> {props.newLabel}
              </Button>
            )}
          </>
        }
      />
      <DataTable<T>
        resource={resource}
        columns={columns}
        defaultSort={props.defaultSort}
        search={props.search}
        searchPlaceholder={props.searchPlaceholder}
        baseFilters={props.baseFilters}
        toolbar={props.toolbar}
        onRowClick={
          props.onOpen ??
          (can(`${permission}.update`) ? (row) => setEditing(row) : undefined)
        }
      />
      {props.footer}
      {editing !== undefined && (
        <RegisterDialog
          props={props}
          row={editing}
          onClose={() => setEditing(undefined)}
        />
      )}
    </div>
  );
}
