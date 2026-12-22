/**
 * Usuários (04 §4): the people of the company and their invitations, for the owner (and whoever
 * has users.*). The members come from GET /users (paged, no search nor sort); a member is
 * blocked and approved again by its status (suspended, active), edited in its profiles and
 * stores. A member is never removed: blocking is how someone leaves the company. PUT /users/{id} replaces the membership whole, so every change sends
 * the member as it is with the change (memberBody). The invitations (GET /users/invitations, the
 * whole list) are sent, resent and revoked. The API keeps its rules: only an owner gives the
 * owner profile, and the last active owner cannot be blocked nor lose it (409 last_owner). In an
 * emergency (the phone and the recovery codes lost), an owner turns off the second factor of an
 * active member (POST /users/{id}/reset-mfa): their sessions end and they get an e-mail. An owner
 * also turns the sign in with Google and Apple of a member off, at their request, and on again
 * (POST /users/{id}/disable-social-login, /enable-social-login, 02 §5.7).
 */
import type { Invitation, InviteInput } from '@/api/enrollment';
import { useCallback, useMemo, useState } from 'react';
import { api, errorMessage } from '@/api/client';
import type { Schema } from '@/api/types';
import { useAuth } from '@/auth/auth-context';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { formatDate, formatDateTime } from '@/shared/format';
import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { ColumnDef } from '@/components/erp/data-table/table';
import {
  Ban,
  CircleCheck,
  LinkBreak,
  LinkSimple,
  LoaderCircle,
  MailPlus,
  MoreHorizontal,
  Pencil,
  RotateCw,
  Send,
  ShieldCheck,
  ShieldOff,
  XCircle,
} from '@/components/icons';
import {
  useForm,
  type Control,
  type FieldPath,
  type FieldValues,
} from 'react-hook-form';
import { toast } from 'sonner';
import { z } from 'zod';
import { applyApiErrors } from '@/lib/forms';
import { useStore } from '@/providers/store-provider';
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
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import {
  Form,
  FormDescription,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from '@/components/ui/form';
import { Skeleton } from '@/components/ui/skeleton';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { HistorySection } from '@/components/erp/audit-timeline';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { DataTable } from '@/components/erp/data-table';
import { TextField } from '@/components/erp/fields';
import { FormAlert } from '@/components/erp/form-alert';
import { UserAvatar } from '@/components/erp/user-avatar';

export type Member = Schema<'MemberView'>;
type Device = Schema<'SyncDevice'>;
export type { Invitation } from '@/api/enrollment';
type Role = Schema<'Role'>;

const OWNER = 'owner';

export const MEMBER_STATUS: Record<
  Member['status'],
  { label: string; variant: 'success' | 'danger' }
> = {
  active: { label: 'Ativo', variant: 'success' },
  suspended: { label: 'Bloqueado', variant: 'danger' },
};

export const INVITATION_STATUS: Record<
  Invitation['status'],
  { label: string; variant: 'warning' | 'success' | 'secondary' | 'danger' }
> = {
  pending: { label: 'Pendente', variant: 'warning' },
  accepted: { label: 'Aceito', variant: 'success' },
  revoked: { label: 'Revogado', variant: 'secondary' },
  expired: { label: 'Expirado', variant: 'danger' },
};

/**
 * The body of PUT /users/{id}, which replaces the membership as a whole (a field left out is
 * reset: no stores, no job title, commission 0): the member as it is, with the changes.
 */
export function memberBody(
  member: Member,
  changes: Partial<Schema<'MemberUpdate'>> = {},
): Schema<'MemberUpdate'> {
  return {
    roleIds: member.roles.map((role) => role.id),
    storeIds: member.storeIds,
    status: member.status,
    jobTitle: member.jobTitle ?? undefined,
    commissionPercent: member.commissionPercent,
    defaultStoreId: member.defaultStoreId ?? undefined,
    ...changes,
  };
}

/** The profiles of the company, by name; the owner profile only for an owner, who alone gives it. */
function useRoles() {
  const { company, can, roles: mine } = useAuth();
  const query = useQuery({
    queryKey: ['roles', company?.id, 'options'],
    queryFn: ({ signal }) =>
      api
        .page<Role>('/roles', { page: 0, size: 200 }, signal)
        .then((page) => page.rows),
    enabled: can('roles.read'),
  });
  const callerOwner = mine.includes(OWNER);
  const options = useMemo(
    () =>
      (query.data ?? [])
        .filter((role) => callerOwner || role.code !== OWNER)
        .sort((a, b) => a.name.localeCompare(b.name, 'pt-BR'))
        .map((role) => ({
          value: role.id,
          label: role.name,
          description: role.description ?? undefined,
        })),
    [query.data, callerOwner],
  );
  return {
    options,
    all: query.data ?? [],
    isLoading: query.isLoading,
    callerOwner,
  };
}

interface CheckOption {
  value: string;
  label: string;
  description?: string;
}

/** A list of checkboxes over an array of ids. */
function CheckListField<T extends FieldValues>({
  control,
  name,
  label,
  description,
  options,
  empty,
}: {
  control: Control<T>;
  name: FieldPath<T>;
  label: string;
  description?: string;
  options: CheckOption[];
  empty?: string;
}) {
  return (
    <FormField
      control={control}
      name={name}
      render={({ field }) => {
        const value = (field.value ?? []) as string[];
        const toggle = (id: string, on: boolean) =>
          field.onChange(
            on ? [...value, id] : value.filter((item) => item !== id),
          );
        return (
          <FormItem>
            <FormLabel>{label}</FormLabel>
            {description && <FormDescription>{description}</FormDescription>}
            <div className="max-h-56 space-y-1 overflow-y-auto rounded-md border p-2">
              {options.length === 0 && (
                <p className="px-1 py-2 text-sm text-muted-foreground">
                  {empty ?? 'Nenhuma opção.'}
                </p>
              )}
              {options.map((option) => (
                <label
                  key={option.value}
                  className="flex cursor-pointer items-start gap-2.5 rounded-md px-1.5 py-1.5 hover:bg-muted"
                >
                  <Checkbox
                    className="mt-0.5"
                    checked={value.includes(option.value)}
                    onCheckedChange={(on) => toggle(option.value, on === true)}
                  />
                  <span className="min-w-0 text-sm">
                    <span className="font-medium">{option.label}</span>
                    {option.description && (
                      <span className="block text-xs text-muted-foreground">
                        {option.description}
                      </span>
                    )}
                  </span>
                </label>
              ))}
            </div>
            <FormMessage />
          </FormItem>
        );
      }}
    />
  );
}

const inviteSchema = z.object({
  email: z
    .string()
    .trim()
    .min(1, 'Informe o e-mail.')
    .email('E-mail inválido.')
    .max(255),
  name: z.string().trim().max(255),
  roleIds: z.array(z.string()).min(1, 'Escolha pelo menos um perfil.'),
  storeIds: z.array(z.string()),
});
type InviteValues = z.infer<typeof inviteSchema>;

function InviteDialog({ onClose }: { onClose: () => void }) {
  const queryClient = useQueryClient();
  const { stores } = useStore();
  const roles = useRoles();
  const [error, setError] = useState<string | null>(null);
  const form = useForm<InviteValues>({
    resolver: zodResolver(inviteSchema),
    defaultValues: { email: '', name: '', roleIds: [], storeIds: [] },
  });
  const send = useMutation({
    mutationFn: (values: InviteValues) =>
      api.post<Invitation>('/users/invitations', {
        email: values.email.trim(),
        name: values.name.trim() || undefined,
        roleIds: values.roleIds,
        storeIds: values.storeIds,
      } satisfies InviteInput),
    onSuccess: (invitation) => {
      toast.success(`Convite na fila de envio para ${invitation.email}.`);
      queryClient.invalidateQueries({ queryKey: ['users'] });
      onClose();
    },
    onError: (e) => setError(applyApiErrors(form, e)),
  });
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-lg">
        <Form {...form}>
          <form
            onSubmit={form.handleSubmit(
              (values) => (setError(null), send.mutate(values)),
            )}
            noValidate
          >
            <DialogHeader>
              <DialogTitle>Convidar usuário</DialogTitle>
              <DialogDescription>
                O link vale por sete dias. Reenviar o convite invalida o link anterior e exige que a pessoa reinicie o aceite.
              </DialogDescription>
            </DialogHeader>
            <div className="space-y-4 py-4">
              <FormAlert message={error} onClose={() => setError(null)} />
              <div className="grid gap-4 sm:grid-cols-2">
                <TextField
                  control={form.control}
                  name="email"
                  label="E-mail"
                  type="email"
                  autoComplete="off"
                  autoFocus
                />
                <TextField
                  control={form.control}
                  name="name"
                  label="Nome (opcional)"
                />
              </div>
              {roles.isLoading ? (
                <Skeleton className="h-32 w-full" />
              ) : (
                <CheckListField
                  control={form.control}
                  name="roleIds"
                  label="Perfis"
                  description="O que a pessoa pode fazer no sistema."
                  options={roles.options}
                />
              )}
              {stores.length > 1 && (
                <CheckListField
                  control={form.control}
                  name="storeIds"
                  label="Lojas"
                  description="Nenhuma marcada: todas as lojas."
                  options={stores.map((store) => ({
                    value: store.id,
                    label: store.name,
                  }))}
                />
              )}
            </div>
            <DialogFooter>
              <Button type="button" variant="outline" onClick={onClose}>
                Voltar
              </Button>
              <Button type="submit" disabled={send.isPending}>
                {send.isPending ? (
                  <LoaderCircle className="animate-spin" />
                ) : (
                  <Send />
                )}{' '}
                Enviar convite
              </Button>
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
}

const accessSchema = z.object({
  roleIds: z.array(z.string()).min(1, 'Escolha pelo menos um perfil.'),
  storeIds: z.array(z.string()),
  jobTitle: z.string().trim().max(255),
});
type AccessValues = z.infer<typeof accessSchema>;

/** The Histórico of the access (role, stores, status): users.audit only. */
function MemberHistory({ member }: { member: Member }) {
  const { can } = useAuth();
  return can('users.audit') ? <HistorySection resource="/users" id={member.id} /> : null;
}

function AccessDialog({
  member,
  onClose,
}: {
  member: Member;
  onClose: () => void;
}) {
  const queryClient = useQueryClient();
  const { stores } = useStore();
  const roles = useRoles();
  const [error, setError] = useState<string | null>(null);
  const form = useForm<AccessValues>({
    resolver: zodResolver(accessSchema),
    defaultValues: {
      roleIds: member.roles.map((role) => role.id),
      storeIds: member.storeIds,
      jobTitle: member.jobTitle ?? '',
    },
  });
  // A non-owner does not see the owner profile; a member who is an owner keeps it as it is
  const ownerRole = roles.all.find((role) => role.code === OWNER);
  const keepsOwner = !roles.callerOwner && member.isOwner && ownerRole;
  const save = useMutation({
    mutationFn: (values: AccessValues) =>
      api.put<Member>(
        `/users/${member.id}`,
        memberBody(member, {
          roleIds:
            keepsOwner && !values.roleIds.includes(ownerRole.id)
              ? [...values.roleIds, ownerRole.id]
              : values.roleIds,
          storeIds: values.storeIds,
          jobTitle: values.jobTitle.trim() || undefined,
          // A default store outside the stores chosen is let go
          defaultStoreId:
            member.defaultStoreId &&
            (values.storeIds.length === 0 ||
              values.storeIds.includes(member.defaultStoreId))
              ? member.defaultStoreId
              : undefined,
        }),
      ),
    onSuccess: () => {
      toast.success('Acesso atualizado.');
      queryClient.invalidateQueries({ queryKey: ['users'] });
      onClose();
    },
    onError: (e) => setError(applyApiErrors(form, e)),
  });
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-lg">
        <Form {...form}>
          <form
            onSubmit={form.handleSubmit(
              (values) => (setError(null), save.mutate(values)),
            )}
            noValidate
          >
            <DialogHeader>
              <DialogTitle>Acesso de {member.user.name}</DialogTitle>
              <DialogDescription>{member.user.email}</DialogDescription>
            </DialogHeader>
            <div className="space-y-4 py-4">
              <FormAlert message={error} onClose={() => setError(null)} />
              <TextField
                control={form.control}
                name="jobTitle"
                label="Cargo (opcional)"
              />
              {roles.isLoading ? (
                <Skeleton className="h-32 w-full" />
              ) : (
                <CheckListField
                  control={form.control}
                  name="roleIds"
                  label="Perfis"
                  options={roles.options}
                />
              )}
              {stores.length > 1 && (
                <CheckListField
                  control={form.control}
                  name="storeIds"
                  label="Lojas"
                  description="Nenhuma marcada: todas as lojas."
                  options={stores.map((store) => ({
                    value: store.id,
                    label: store.name,
                  }))}
                />
              )}
              <DevicesSection member={member} />
              <MemberHistory member={member} />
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

const PLATFORM: Record<Device['platform'], string> = {
  android: 'Android',
  ios: 'iPhone',
  windows: 'Windows',
};

const deviceNumber = (device: Device) => String(device.number).padStart(3, '0');

/**
 * The devices that keep the company offline for the member (docs/13 §3.1): the desktop and the
 * phones, with their queue. Disconnecting one makes it erase what it keeps the next time it
 * talks to the API; what was in its queue and never arrived is lost.
 */
function DevicesSection({ member }: { member: Member }) {
  const { company, can } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const devices = useQuery({
    queryKey: ['sync-devices', company?.id, member.user.id],
    queryFn: ({ signal }) =>
      api.get<Device[]>(
        '/sync/devices',
        { userId: member.user.id },
        { signal },
      ),
  });
  const active = (devices.data ?? []).filter((device) => !device.revokedAt);
  if (devices.isLoading) return <Skeleton className="h-12 w-full" />;
  if (!active.length) return null;
  const revoke = (device: Device) =>
    confirm({
      title: `Desconectar ${device.name ?? 'o aparelho'} ${deviceNumber(device)}?`,
      description:
        device.pending > 0
          ? `O aparelho tem ${device.pending} ${device.pending === 1 ? 'item' : 'itens'} na fila que ainda não chegaram e serão perdidos. Na próxima vez que falar com o sistema, ele apaga o que guarda e pede para entrar de novo.`
          : 'Na próxima vez que falar com o sistema, o aparelho apaga o que guarda e pede para entrar de novo.',
      confirmLabel: 'Desconectar',
      destructive: true,
      action: async () => {
        await api.delete(`/sync/devices/${device.id}`);
        queryClient.invalidateQueries({ queryKey: ['sync-devices'] });
        toast.success('Aparelho desconectado.');
      },
    });
  return (
    <div className="space-y-2" data-testid="member-devices">
      <div className="text-sm font-medium text-foreground">
        Aparelhos que trabalham sem conexão
      </div>
      <ul className="divide-y divide-border rounded-md border border-border">
        {active.map((device) => (
          <li key={device.id} className="flex items-center gap-3 px-3 py-2 text-sm">
            <div className="min-w-0 grow">
              <div className="truncate font-medium text-foreground">
                {device.name ?? PLATFORM[device.platform]} · {deviceNumber(device)}
              </div>
              <div className="text-xs text-muted-foreground">
                {PLATFORM[device.platform]} · visto em{' '}
                {formatDateTime(device.lastSeenAt)}
                {device.pending > 0 && ` · ${device.pending} na fila`}
              </div>
            </div>
            {can('users.update') && (
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={() => revoke(device)}
              >
                Desconectar
              </Button>
            )}
          </li>
        ))}
      </ul>
    </div>
  );
}

/** Block and approve a member, each confirmed; the 409 of the last owner is shown in the dialog. */
function useMemberActions() {
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const done = useCallback(
    (message: string) => {
      queryClient.invalidateQueries({ queryKey: ['users'] });
      toast.success(message);
    },
    [queryClient],
  );
  const block = useCallback(
    (member: Member) =>
      confirm({
        title: `Bloquear ${member.user.name}?`,
        description:
          'A pessoa deixa de acessar a empresa e as sessões abertas nela são encerradas. Os registros dela continuam no sistema, e você pode aprovar o acesso de novo quando quiser.',
        confirmLabel: 'Bloquear',
        destructive: true,
        action: async () => {
          await api.put(
            `/users/${member.id}`,
            memberBody(member, { status: 'suspended' }),
          );
          done(`${member.user.name} foi bloqueado.`);
        },
      }),
    [confirm, done],
  );
  const approve = useCallback(
    (member: Member) =>
      confirm({
        title: `Aprovar o acesso de ${member.user.name}?`,
        description:
          'A pessoa volta a acessar a empresa, com os mesmos perfis e lojas de antes.',
        confirmLabel: 'Aprovar acesso',
        action: async () => {
          await api.put(
            `/users/${member.id}`,
            memberBody(member, { status: 'active' }),
          );
          done(`O acesso de ${member.user.name} foi aprovado.`);
        },
      }),
    [confirm, done],
  );
  const resetMfa = useCallback(
    (member: Member) =>
      confirm({
        title: `Desativar a verificação em duas etapas de ${member.user.name}?`,
        description:
          'Use só numa emergência: quando a pessoa perdeu o celular e os códigos de recuperação. Depois de conferir que é mesmo ela quem pede, a conta passa a entrar só com a senha, as sessões abertas são encerradas e ela recebe um e-mail. Fica registrado no histórico.',
        confirmLabel: 'Desativar',
        destructive: true,
        action: async () => {
          await api.post(`/users/${member.id}/reset-mfa`, {});
          done(
            `A verificação em duas etapas de ${member.user.name} foi desativada.`,
          );
        },
      }),
    [confirm, done],
  );
  const disableSocial = useCallback(
    (member: Member) =>
      confirm({
        title: `Desativar o login com Google e Apple de ${member.user.name}?`,
        description:
          'Para quando a pessoa pedir, ou por segurança da empresa: as contas Google e Apple conectadas são desconectadas, as sessões abertas são encerradas e ela passa a entrar só com o e-mail e a senha. Ela recebe um e-mail, e fica registrado no histórico.',
        confirmLabel: 'Desativar',
        destructive: true,
        action: async () => {
          await api.post(`/users/${member.id}/disable-social-login`, {});
          done(`O login com Google e Apple de ${member.user.name} foi desativado.`);
        },
      }),
    [confirm, done],
  );
  const enableSocial = useCallback(
    (member: Member) =>
      confirm({
        title: `Reativar o login com Google e Apple de ${member.user.name}?`,
        description: 'A pessoa poderá conectar de novo as contas Google e Apple e entrar com elas. Ela recebe um e-mail.',
        confirmLabel: 'Reativar',
        action: async () => {
          await api.post(`/users/${member.id}/enable-social-login`, {});
          done(`O login com Google e Apple de ${member.user.name} foi reativado.`);
        },
      }),
    [confirm, done],
  );
  return { block, approve, resetMfa, disableSocial, enableSocial };
}

function MembersTab({ onEdit }: { onEdit: (member: Member) => void }) {
  const { can, user, roles: myRoles } = useAuth();
  const owner = myRoles.includes(OWNER);
  const { stores } = useStore();
  const { block, approve, resetMfa, disableSocial, enableSocial } = useMemberActions();
  const columns = useMemo<ColumnDef<Member>[]>(
    () => [
      {
        id: 'user',
        header: 'Usuário',
        cell: ({ row }) => (
          <div className="flex items-center gap-3">
            <UserAvatar
              user={{ name: row.original.user.name, avatarThumbUrl: null }}
              className="size-8"
            />
            <div className="min-w-0">
              <div className="truncate font-medium text-foreground">
                {row.original.user.name}
                {row.original.user.id === user?.id && (
                  <span className="ms-1.5 text-xs font-normal text-muted-foreground">
                    (você)
                  </span>
                )}
                {row.original.user.mfaEnabled && (
                  <ShieldCheck
                    className="ms-1.5 inline size-3.5 text-emerald-600 dark:text-emerald-400"
                    aria-label="Verificação em duas etapas ativa"
                  >
                    <title>Verificação em duas etapas ativa</title>
                  </ShieldCheck>
                )}
                {row.original.user.socialProviders.length > 0 && (
                  <LinkSimple className="ms-1.5 inline size-3.5 text-muted-foreground" aria-label="Contas conectadas">
                    <title>
                      Entra também com {row.original.user.socialProviders.map((p) => (p === 'apple' ? 'Apple' : 'Google')).join(' e ')}
                    </title>
                  </LinkSimple>
                )}
                {!row.original.user.socialLoginEnabled && (
                  <LinkBreak className="ms-1.5 inline size-3.5 text-muted-foreground" aria-label="Login com Google e Apple desativado">
                    <title>Login com Google e Apple desativado</title>
                  </LinkBreak>
                )}
              </div>
              <div className="truncate text-xs text-muted-foreground">
                {[row.original.user.email, row.original.jobTitle]
                  .filter(Boolean)
                  .join(' · ')}
              </div>
            </div>
          </div>
        ),
        size: 300,
      },
      {
        id: 'roles',
        header: 'Perfis',
        cell: ({ row }) => (
          <div className="flex flex-wrap gap-1">
            {row.original.roles.map((role) => (
              <Badge
                key={role.id}
                variant={role.code === OWNER ? 'primary' : 'secondary'}
              >
                {role.name}
              </Badge>
            ))}
          </div>
        ),
        size: 220,
        meta: { cellClassName: 'whitespace-normal' },
      },
      {
        id: 'stores',
        header: 'Lojas',
        cell: ({ row }) =>
          row.original.storeIds.length === 0
            ? 'Todas'
            : row.original.storeIds
                .map(
                  (id) => stores.find((store) => store.id === id)?.name ?? '—',
                )
                .join(', '),
        size: 160,
      },
      {
        id: 'status',
        header: 'Situação',
        cell: ({ row }) => (
          <Badge variant={MEMBER_STATUS[row.original.status].variant}>
            {MEMBER_STATUS[row.original.status].label}
          </Badge>
        ),
        size: 110,
      },
      {
        id: 'joinedAt',
        header: 'Desde',
        cell: ({ row }) => formatDate(row.original.joinedAt),
        size: 110,
      },
      {
        id: 'actions',
        header: () => null,
        cell: ({ row }) => {
          const member = row.original;
          const self = member.user.id === user?.id;
          if (!can('users.update')) return null;
          // The clicks of the menu (in a portal) bubble to the row in React, which opens the edit
          return (
            <div onClick={(event) => event.stopPropagation()}>
              <DropdownMenu>
                <DropdownMenuTrigger asChild>
                  <Button
                    variant="ghost"
                    size="icon-sm"
                    aria-label={`Ações de ${member.user.name}`}
                  >
                    <MoreHorizontal />
                  </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end">
                  <DropdownMenuItem onSelect={() => onEdit(member)}>
                    <Pencil /> Editar perfis e lojas
                  </DropdownMenuItem>
                  {!self && member.status === 'active' && (
                    <DropdownMenuItem
                      onSelect={() => block(member)}
                      className="text-destructive focus:text-destructive"
                    >
                      <Ban /> Bloquear
                    </DropdownMenuItem>
                  )}
                  {member.status === 'suspended' && (
                    <DropdownMenuItem onSelect={() => approve(member)}>
                      <CircleCheck /> Aprovar acesso
                    </DropdownMenuItem>
                  )}
                  {owner &&
                    !self &&
                    member.status === 'active' &&
                    member.user.mfaEnabled && (
                      <DropdownMenuItem
                        onSelect={() => resetMfa(member)}
                        className="text-destructive focus:text-destructive"
                      >
                        <ShieldOff /> Desativar verificação em duas etapas
                      </DropdownMenuItem>
                    )}
                  {owner && member.status === 'active' && member.user.socialLoginEnabled && (
                    <DropdownMenuItem onSelect={() => disableSocial(member)} className="text-destructive focus:text-destructive">
                      <LinkBreak /> Desativar login com Google e Apple
                    </DropdownMenuItem>
                  )}
                  {owner && member.status === 'active' && !member.user.socialLoginEnabled && (
                    <DropdownMenuItem onSelect={() => enableSocial(member)}>
                      <LinkSimple /> Reativar login com Google e Apple
                    </DropdownMenuItem>
                  )}
                </DropdownMenuContent>
              </DropdownMenu>
            </div>
          );
        },
        size: 60,
        meta: { cellClassName: 'text-end' },
      },
    ],
    [can, user?.id, owner, stores, block, approve, resetMfa, disableSocial, enableSocial, onEdit],
  );
  return (
    <DataTable<Member>
      resource="/users"
      columns={columns}
      search={false}
      onRowClick={can('users.update') ? onEdit : undefined}
    />
  );
}

function InvitationsTab({
  invitations,
  isLoading,
  error,
}: {
  invitations: Invitation[];
  isLoading: boolean;
  error: unknown;
}) {
  const { can } = useAuth();
  const roles = useRoles();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const roleName = (id: string) =>
    roles.all.find((role) => role.id === id)?.name;

  const resend = useMutation({
    mutationFn: (invitation: Invitation) =>
      api.post<Invitation>(`/users/invitations/${invitation.id}/resend`),
    onSuccess: (invitation) => {
      toast.success(`Novo convite na fila de envio para ${invitation.email}.`);
      queryClient.invalidateQueries({ queryKey: ['users', 'invitations'] });
    },
    onError: (e) => toast.error(errorMessage(e)),
  });
  const revoke = (invitation: Invitation) =>
    confirm({
      title: `Revogar o convite de ${invitation.email}?`,
      description:
        'O link do e-mail deixa de funcionar. Você pode convidar a pessoa de novo depois.',
      confirmLabel: 'Revogar',
      destructive: true,
      action: async () => {
        await api.delete(`/users/invitations/${invitation.id}`);
        queryClient.invalidateQueries({ queryKey: ['users', 'invitations'] });
        toast.success('Convite revogado.');
      },
    });

  return (
    <div className="overflow-hidden rounded-lg border">
      <Table className="table-fixed" style={{ minWidth: 760 }}>
        <TableHeader className="bg-muted">
          <TableRow>
            <TableHead className="w-[30%] text-muted-foreground">
              Convidado
            </TableHead>
            <TableHead className="w-[25%] text-muted-foreground">
              Perfis
            </TableHead>
            <TableHead className="w-28 text-muted-foreground">
              Situação
            </TableHead>
            <TableHead className="w-40 text-muted-foreground">
              Enviado em
            </TableHead>
            <TableHead className="w-32 text-muted-foreground">
              Expira em
            </TableHead>
            <TableHead className="w-24" />
          </TableRow>
        </TableHeader>
        <TableBody>
          {isLoading ? (
            Array.from({ length: 3 }, (_, index) => (
              <TableRow key={index}>
                {Array.from({ length: 6 }, (_, cell) => (
                  <TableCell key={cell}>
                    <Skeleton className="h-4 w-full max-w-32" />
                  </TableCell>
                ))}
              </TableRow>
            ))
          ) : invitations.length === 0 ? (
            <TableRow>
              <TableCell
                colSpan={6}
                className="h-24 text-center whitespace-normal text-muted-foreground"
              >
                {error ? errorMessage(error) : 'Nenhum convite enviado.'}
              </TableCell>
            </TableRow>
          ) : (
            invitations.map((invitation) => {
              const status = INVITATION_STATUS[invitation.status];
              const open =
                invitation.status === 'pending' ||
                invitation.status === 'expired';
              return (
                <TableRow key={invitation.id}>
                  <TableCell className="truncate">
                    <div className="truncate font-medium text-foreground">
                      {invitation.email}
                    </div>
                    {invitation.name && (
                      <div className="truncate text-xs text-muted-foreground">
                        {invitation.name}
                      </div>
                    )}
                  </TableCell>
                  <TableCell className="truncate">
                    {invitation.roleIds
                      .map(roleName)
                      .filter(Boolean)
                      .join(', ') || '—'}
                  </TableCell>
                  <TableCell>
                    <Badge variant={status.variant}>{status.label}</Badge>
                  </TableCell>
                  <TableCell className="truncate">
                    {formatDateTime(invitation.createdAt)}
                  </TableCell>
                  <TableCell className="truncate">
                    {open ? formatDate(invitation.expiresAt) : '—'}
                  </TableCell>
                  <TableCell className="text-end">
                    {can('users.invite') && open && (
                      <div className="flex justify-end gap-1">
                        <Button
                          variant="ghost"
                          size="icon-sm"
                          aria-label={`Reenviar o convite de ${invitation.email}`}
                          title="Reenviar"
                          disabled={resend.isPending}
                          onClick={() => resend.mutate(invitation)}
                        >
                          {resend.isPending &&
                          resend.variables?.id === invitation.id ? (
                            <LoaderCircle className="animate-spin" />
                          ) : (
                            <RotateCw />
                          )}
                        </Button>
                        {invitation.status === 'pending' && (
                          <Button
                            variant="ghost"
                            size="icon-sm"
                            aria-label={`Revogar o convite de ${invitation.email}`}
                            title="Revogar"
                            onClick={() => revoke(invitation)}
                          >
                            <XCircle />
                          </Button>
                        )}
                      </div>
                    )}
                  </TableCell>
                </TableRow>
              );
            })
          )}
        </TableBody>
      </Table>
    </div>
  );
}

export function UsersPage() {
  const { can, company } = useAuth();
  const [inviting, setInviting] = useState(false);
  const [editing, setEditing] = useState<Member | null>(null);
  const invitations = useQuery({
    queryKey: ['users', 'invitations', company?.id],
    queryFn: ({ signal }) =>
      api.get<Invitation[]>('/users/invitations', undefined, { signal }),
  });
  const pending = (invitations.data ?? []).filter(
    (invitation) => invitation.status === 'pending',
  ).length;
  return (
    <div>
      <PageToolbar
        description="Quem acessa a empresa, com que perfis e em quais lojas."
        actions={
          can('users.invite') &&
          can('roles.read') && (
            <Button onClick={() => setInviting(true)}>
              <MailPlus /> Convidar usuário
            </Button>
          )
        }
      />
      <Tabs defaultValue="members">
        <TabsList className="mb-4">
          <TabsTrigger value="members">Usuários</TabsTrigger>
          <TabsTrigger value="invitations">
            Convites
            {pending > 0 && (
              <Badge variant="warning" className="ms-1.5">
                {pending}
              </Badge>
            )}
          </TabsTrigger>
        </TabsList>
        <TabsContent value="members">
          <MembersTab onEdit={setEditing} />
        </TabsContent>
        <TabsContent value="invitations">
          <InvitationsTab
            invitations={invitations.data ?? []}
            isLoading={invitations.isLoading}
            error={invitations.error}
          />
        </TabsContent>
      </Tabs>
      {inviting && <InviteDialog onClose={() => setInviting(false)} />}
      {editing && (
        <AccessDialog member={editing} onClose={() => setEditing(null)} />
      )}
    </div>
  );
}
