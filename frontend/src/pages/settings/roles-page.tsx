/**
 * Perfis e permissões (04 §4.3): the roles of the company, with what each may do. The owner role
 * passes every check and is never edited; the system roles keep their code (the API refuses
 * another) but their name and permissions change; a role in use by a member is not deleted
 * (409). The trash of roles asks roles.delete: the catalog has no roles.trash.
 */
import { useMemo, useState } from 'react';
import { api } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { ColumnDef, HeaderContext, RowData } from '@/components/erp/data-table/table';
import { LoaderCircle, Lock } from '@/components/icons';
import { useForm } from 'react-hook-form';
import { toast } from 'sonner';
import { z } from 'zod';
import { applyApiErrors } from '@/lib/forms';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Form, FormField, FormItem, FormMessage } from '@/components/ui/form';
import { DataTableColumnHeader } from '@/components/erp/data-table';
import { TextareaField, TextField } from '@/components/erp/fields';
import { HistorySection } from '@/components/erp/audit-timeline';
import { FormAlert } from '@/components/erp/form-alert';
import { RegisterPage } from '@/components/erp/register-page';
import { TrashPage } from '@/components/erp/trash-page';

export interface Role {
  id: string;
  code: string;
  name: string;
  description: string | null;
  isSystem: boolean;
  permissionCodes: string[];
}

interface Module {
  module: string;
  permissions: { code: string; description: string }[];
}

const OWNER = 'owner';

export const MODULE_LABEL: Record<string, string> = {
  company: 'Empresa',
  fiscal: 'Fiscal',
  users: 'Usuários e perfis',
  stores: 'Lojas e depósitos',
  partners: 'Clientes e fornecedores',
  catalog: 'Catálogo',
  stock: 'Estoque',
  purchases: 'Compras',
  sales: 'Vendas e caixa',
  service_orders: 'Ordens de serviço',
  finance: 'Financeiro',
  reports: 'Relatórios',
  audit: 'Auditoria',
};

const schema = z.object({
  code: z
    .string()
    .trim()
    .min(1, 'Informe o código.')
    .max(50)
    .regex(
      /^[a-z][a-z0-9_]*$/,
      'Letras minúsculas, números e _ (ex.: caixa_loja).',
    ),
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  description: z.string().max(1000),
  permissionCodes: z.array(z.string()),
});
type Values = z.infer<typeof schema>;

function useModules() {
  return (
    useQuery({
      queryKey: ['permissions'],
      queryFn: () => api.get<Module[]>('/permissions'),
      staleTime: Infinity,
    }).data ?? []
  );
}

/** The order of the actions of an entity: what it sees first, then what it changes. */
const ACTIONS = ['read', 'create', 'update', 'delete', 'trash', 'audit'];
const rank = (code: string) => {
  const [entity, action] = [
    code.slice(0, code.lastIndexOf('.')),
    code.slice(code.lastIndexOf('.') + 1),
  ];
  const index = ACTIONS.indexOf(action);
  return [entity, index < 0 ? ACTIONS.length : index, action] as const;
};
/** The permissions of a module by entity, and in each the actions in ACTIONS order. */
const ordered = (permissions: Module['permissions']) =>
  [...permissions].sort((a, b) => {
    const [ea, ia, aa] = rank(a.code);
    const [eb, ib, ab] = rank(b.code);
    return ea.localeCompare(eb) || ia - ib || aa.localeCompare(ab);
  });

/** A slug of the name, for the code of a new role. */
const slug = (text: string) =>
  text
    .normalize('NFD')
    .replace(/[̀-ͯ]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '_')
    .replace(/^_+|_+$/g, '')
    .replace(/^(\d)/, 'p_$1')
    .slice(0, 50);

function Permissions({
  modules,
  value,
  onChange,
  disabled,
}: {
  modules: Module[];
  value: string[];
  onChange: (codes: string[]) => void;
  disabled?: boolean;
}) {
  const chosen = new Set(value);
  const set = (codes: string[], on: boolean) => {
    const next = new Set(chosen);
    codes.forEach((code) => (on ? next.add(code) : next.delete(code)));
    onChange([...next].sort());
  };
  return (
    <div className="max-h-[50vh] space-y-4 overflow-y-auto rounded-lg border border-border p-3">
      {modules.map((module) => {
        const codes = module.permissions.map((permission) => permission.code);
        const count = codes.filter((code) => chosen.has(code)).length;
        const all = count === codes.length;
        return (
          <fieldset key={module.module} className="space-y-1.5">
            <legend className="flex w-full items-center gap-2 text-sm font-medium text-foreground">
              <Checkbox
                checked={all ? true : count > 0 ? 'indeterminate' : false}
                onCheckedChange={() => set(codes, !all)}
                disabled={disabled}
                aria-label={`Tudo de ${MODULE_LABEL[module.module] ?? module.module}`}
              />
              {MODULE_LABEL[module.module] ?? module.module}
              <span className="text-xs font-normal text-muted-foreground">
                {count} de {codes.length}
              </span>
            </legend>
            <div className="gap-6 ps-6 sm:columns-2 [&>label]:mb-1">
              {ordered(module.permissions).map((permission) => (
                <label
                  key={permission.code}
                  className="flex break-inside-avoid items-center gap-2 text-sm text-muted-foreground has-[button:enabled]:cursor-pointer"
                >
                  <Checkbox
                    checked={chosen.has(permission.code)}
                    onCheckedChange={(on) =>
                      set([permission.code], on === true)
                    }
                    disabled={disabled}
                  />
                  {permission.description}
                </label>
              ))}
            </div>
          </fieldset>
        );
      })}
    </div>
  );
}

function RoleDialog({
  role,
  onClose,
}: {
  role: Role | null;
  onClose: () => void;
}) {
  const queryClient = useQueryClient();
  const modules = useModules();
  const [error, setError] = useState<string | null>(null);
  const { can } = useAuth();
  const owner = role?.code === OWNER;
  // Without roles.update (or roles.create) the role is only seen
  const readOnly = owner || !can(role ? 'roles.update' : 'roles.create');
  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: {
      code: role?.code ?? '',
      name: role?.name ?? '',
      description: role?.description ?? '',
      permissionCodes: role?.permissionCodes ?? [],
    },
  });
  const save = useMutation({
    mutationFn: (values: Values) => {
      const body = {
        code: values.code.trim(),
        name: values.name.trim(),
        description: values.description.trim() || null,
        permissionCodes: values.permissionCodes,
      };
      return role
        ? api.put(`/roles/${role.id}`, { ...body, id: role.id })
        : api.post('/roles', body);
    },
    onSuccess: () => {
      toast.success(role ? 'Perfil atualizado.' : 'Perfil criado.');
      queryClient.invalidateQueries({ queryKey: ['roles'] });
      onClose();
    },
    onError: (e) => setError(applyApiErrors(form, e)),
  });
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-3xl">
        <Form {...form}>
          <form
            onSubmit={form.handleSubmit(
              (values) => (setError(null), save.mutate(values)),
            )}
            noValidate
          >
            <DialogHeader>
              <DialogTitle>
                {owner ? role.name : role ? 'Editar perfil' : 'Novo perfil'}
              </DialogTitle>
              <DialogDescription>
                {owner
                  ? 'O proprietário pode tudo, inclusive o que for criado depois. Este perfil não é editado.'
                  : 'O que quem tem este perfil pode fazer. Uma pessoa pode ter mais de um perfil: vale a soma.'}
              </DialogDescription>
            </DialogHeader>
            <div className="space-y-4 py-4">
              <FormAlert message={error} onClose={() => setError(null)} />
              {!owner && (
                <div className="grid gap-4 sm:grid-cols-3">
                  <TextField
                    className="sm:col-span-2"
                    control={form.control}
                    name="name"
                    label="Nome"
                    disabled={readOnly}
                    autoFocus
                    onBlur={() => {
                      if (!role && !form.getValues('code'))
                        form.setValue('code', slug(form.getValues('name')));
                    }}
                  />
                  <TextField
                    control={form.control}
                    name="code"
                    label="Código"
                    disabled={readOnly || role?.isSystem}
                    description={
                      role?.isSystem
                        ? 'Perfil do sistema: o código não muda.'
                        : undefined
                    }
                  />
                  <TextareaField
                    className="sm:col-span-3"
                    control={form.control}
                    name="description"
                    label="Descrição"
                    rows={2}
                    disabled={readOnly}
                  />
                </div>
              )}
              {!owner && (
                <FormField
                  control={form.control}
                  name="permissionCodes"
                  render={({ field }) => (
                    <FormItem>
                      <Permissions
                        modules={modules}
                        value={field.value}
                        onChange={field.onChange}
                        disabled={readOnly}
                      />
                      <FormMessage />
                    </FormItem>
                  )}
                />
              )}
              {role && <HistorySection resource="/roles" id={role.id} />}
            </div>
            <DialogFooter>
              <Button type="button" variant="outline" onClick={onClose}>
                {readOnly ? 'Fechar' : 'Voltar'}
              </Button>
              {!readOnly && (
                <Button type="submit" disabled={save.isPending}>
                  {save.isPending && <LoaderCircle className="animate-spin" />}{' '}
                  Salvar
                </Button>
              )}
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
}

const head =
  (title: string) =>
  <T extends RowData>({ column }: HeaderContext<T, unknown>) => (
    <DataTableColumnHeader column={column} title={title} />
  );

export function RolesPage() {
  const { can } = useAuth();
  const modules = useModules();
  const total = modules.reduce(
    (sum, module) => sum + module.permissions.length,
    0,
  );
  const [editing, setEditing] = useState<Role | null | undefined>(undefined);
  const columns = useMemo<ColumnDef<Role>[]>(
    () => [
      {
        id: 'name',
        accessorKey: 'name',
        header: head('Perfil'),
        cell: ({ row }) => (
          <div className="min-w-0">
            <div className="flex items-center gap-2 font-medium text-foreground">
              {row.original.name}
              {row.original.isSystem && (
                <Badge
                  variant={
                    row.original.code === OWNER ? 'primary' : 'secondary'
                  }
                >
                  {row.original.code === OWNER && <Lock className="size-3" />}{' '}
                  Do sistema
                </Badge>
              )}
            </div>
            <div className="truncate text-xs text-muted-foreground">
              {row.original.description ?? row.original.code}
            </div>
          </div>
        ),
        size: 420,
        enableSorting: true,
      },
      {
        id: 'permissions',
        header: head('Permissões'),
        cell: ({ row }) =>
          row.original.code === OWNER
            ? 'Todas'
            : `${row.original.permissionCodes.length} de ${total}`,
        size: 140,
      },
    ],
    [total],
  );
  // The dialog of a role is its own (permissions); RegisterPage gives the list, delete and trash
  return (
    <>
      <RegisterPage<Role, Values>
        resource="/roles"
        permission="roles"
        trashPath="/settings/roles/trash"
        trashPermission="roles.delete"
        newLabel="Novo perfil"
        titles={{ create: 'Novo perfil', edit: 'Editar perfil' }}
        article="O perfil"
        saved={{ created: 'Perfil criado.', updated: 'Perfil atualizado.' }}
        columns={columns}
        defaultSort="name"
        searchPlaceholder="Código ou nome"
        schema={schema}
        defaults={() => ({
          code: '',
          name: '',
          description: '',
          permissionCodes: [],
        })}
        body={(values) => values}
        fields={() => null}
        nameOf={(role) => role.name}
        locked={(role) => role.isSystem}
        onOpen={can('roles.read') ? (role) => setEditing(role) : undefined}
      />
      {editing !== undefined && (
        <RoleDialog role={editing} onClose={() => setEditing(undefined)} />
      )}
    </>
  );
}

export function RoleTrashPage() {
  return (
    <TrashPage<Role>
      resource="/roles"
      title="Lixeira de perfis"
      backTo="/settings/roles"
      permission="roles.delete"
      describe={(role) => ({ name: role.name, detail: role.code })}
    />
  );
}
