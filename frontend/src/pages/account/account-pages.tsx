/**
 * Minha conta (06 §5): the profile with the photo (PUT /auth/me, /auth/me/avatar), the change
 * of password (POST /auth/change-password, which ends the other sessions), the second factor
 * (two-factor-card.tsx), the accounts of Google and Apple (social-login-card.tsx) and the sessions open
 * (GET /auth/sessions, DELETE /auth/sessions/{familyId}).
 */
import { useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Camera, KeyRound, LoaderCircle, LogOut, Monitor, Smartphone, Trash2 } from '@/components/icons';
import { toast } from 'sonner';
import { api, ApiError, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { roleLabel } from '@/shared/labels';
import { formatDateTime, formatPhone } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Skeleton } from '@/components/ui/skeleton';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { FormAlert } from '@/components/erp/form-alert';
import { PasswordInput, PasswordStrength } from '@/components/erp/password-input';
import { UserAvatar } from '@/components/erp/user-avatar';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { SocialLoginCard } from './social-login-card';
import { TwoFactorCard } from './two-factor-card';

/** The field errors of a 422 (fieldErrors / errors by name). */
function fieldErrors(error: unknown): Record<string, string> {
  if (!(error instanceof ApiError)) return {};
  const problem = error.problem as { errors?: Record<string, string[]>; fieldErrors?: Record<string, string[]> };
  const all = problem.errors ?? problem.fieldErrors ?? {};
  return Object.fromEntries(Object.entries(all).map(([key, messages]) => [key, messages[0]]));
}

function FieldError({ message }: { message?: string }) {
  return message ? <p className="text-sm text-destructive">{message}</p> : null;
}

export function ProfilePage() {
  const { user, company, roles, updateProfile, reload } = useAuth();
  const confirm = useConfirm();
  const input = useRef<HTMLInputElement>(null);
  const [values, setValues] = useState({ name: user?.name ?? '', phone: formatPhone(user?.phone ?? '') === '—' ? '' : formatPhone(user?.phone ?? '') });

  const save = useMutation({
    // The error is shown in the form, not in a toast
    onError: () => undefined,
    mutationFn: () => updateProfile({ name: values.name.trim(), phone: values.phone.replace(/\D/g, '') || undefined, locale: user?.locale ?? 'pt-BR' }),
    onSuccess: () => toast.success('Perfil atualizado.'),
  });
  const upload = useMutation({
    mutationFn: (file: File) => {
      const body = new FormData();
      body.append('file', file);
      return api.put('/auth/me/avatar', body);
    },
    onSuccess: async () => {
      await reload();
      toast.success('Foto atualizada.');
    },
    onError: (e) => toast.error(errorMessage(e)),
    onSettled: () => {
      if (input.current) input.current.value = '';
    },
  });
  const removePhoto = () =>
    confirm({
      title: 'Remover a foto?',
      confirmLabel: 'Remover',
      destructive: true,
      action: async () => {
        await api.delete('/auth/me/avatar');
        await reload();
        toast.success('Foto removida.');
      },
    });
  const errors = fieldErrors(save.error);

  return (
    <div>
      <PageToolbar title="Meu perfil" />
      <div className="grid gap-5 lg:grid-cols-3">
        <Card>
          <CardContent className="flex flex-col items-center gap-3 pt-6 text-center">
            <div className="relative">
              <UserAvatar user={user} className="size-28 text-2xl" />
              {upload.isPending && (
                <span className="absolute inset-0 flex items-center justify-center rounded-full bg-background/60">
                  <LoaderCircle className="animate-spin" />
                </span>
              )}
            </div>
            <div>
              <div className="font-semibold text-foreground">{user?.name}</div>
              <div className="text-sm text-muted-foreground">{user?.email}</div>
            </div>
            <div className="flex flex-wrap justify-center gap-1.5">
              {roles.map((role) => (
                <Badge key={role} variant="primary">
                  {roleLabel(role)}
                </Badge>
              ))}
            </div>
            <div className="text-xs text-muted-foreground">{company?.tradeName}</div>
            <input
              ref={input}
              type="file"
              accept="image/png,image/jpeg,image/webp"
              className="hidden"
              aria-label="Foto"
              onChange={(event) => event.target.files?.[0] && upload.mutate(event.target.files[0])}
            />
            <div className="flex gap-2">
              <Button variant="outline" size="sm" disabled={upload.isPending} onClick={() => input.current?.click()}>
                <Camera /> {user?.avatarUrl ? 'Trocar foto' : 'Enviar foto'}
              </Button>
              {user?.avatarUrl && (
                <Button variant="ghost" size="sm" onClick={removePhoto}>
                  <Trash2 /> Remover
                </Button>
              )}
            </div>
          </CardContent>
        </Card>
        <Card className="lg:col-span-2">
          <CardHeader>
            <CardTitle>Dados pessoais</CardTitle>
          </CardHeader>
          <CardContent>
            <form
              className="space-y-4"
              onSubmit={(event) => {
                event.preventDefault();
                save.mutate();
              }}
              noValidate
            >
              {save.error && !Object.keys(errors).length && <FormAlert message={errorMessage(save.error)} />}
              <div className="space-y-2">
                <Label htmlFor="profile-name">Nome</Label>
                <Input id="profile-name" value={values.name} onChange={(event) => setValues({ ...values, name: event.target.value })} />
                <FieldError message={errors.name} />
              </div>
              <div className="grid gap-4 sm:grid-cols-2">
                <div className="space-y-2">
                  <Label htmlFor="profile-email">E-mail</Label>
                  <Input id="profile-email" value={user?.email ?? ''} disabled />
                  <p className="text-xs text-muted-foreground">O e-mail é o seu login e não muda por aqui.</p>
                </div>
                <div className="space-y-2">
                  <Label htmlFor="profile-phone">Celular</Label>
                  <Input id="profile-phone" inputMode="tel" value={values.phone} onChange={(event) => setValues({ ...values, phone: event.target.value })} onBlur={() => values.phone && setValues({ ...values, phone: formatPhone(values.phone) })} />
                  <FieldError message={errors.phone} />
                </div>
              </div>
              <div className="flex justify-end">
                <Button type="submit" disabled={!values.name.trim() || save.isPending}>
                  {save.isPending && <LoaderCircle className="animate-spin" />} Salvar
                </Button>
              </div>
            </form>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}

export function SecurityPage() {
  const queryClient = useQueryClient();
  const [values, setValues] = useState({ current: '', next: '', confirm: '' });
  const change = useMutation({
    // The error is shown in the form, not in a toast
    onError: () => undefined,
    mutationFn: () => api.post('/auth/change-password', { currentPassword: values.current, newPassword: values.next }),
    onSuccess: () => {
      setValues({ current: '', next: '', confirm: '' });
      queryClient.invalidateQueries({ queryKey: ['auth-sessions'] });
      toast.success('Senha alterada. As outras sessões foram encerradas.');
    },
  });
  const errors = fieldErrors(change.error);
  const mismatch = values.confirm !== '' && values.confirm !== values.next;

  return (
    <div>
      <PageToolbar title="Segurança" />
      <Card className="max-w-2xl">
        <CardHeader>
          <CardTitle className="flex items-center gap-2">
            <KeyRound className="size-4.5 text-primary" /> Trocar a senha
          </CardTitle>
        </CardHeader>
        <CardContent>
          <form
            className="space-y-4"
            onSubmit={(event) => {
              event.preventDefault();
              change.mutate();
            }}
            noValidate
          >
            {change.error && !Object.keys(errors).length && <FormAlert message={errorMessage(change.error)} />}
            <div className="space-y-2">
              <Label htmlFor="password-current">Senha atual</Label>
              <PasswordInput id="password-current" autoComplete="current-password" value={values.current} onChange={(event) => setValues({ ...values, current: event.target.value })} />
              <FieldError message={errors.currentPassword} />
            </div>
            <div className="space-y-2">
              <Label htmlFor="password-new">Nova senha</Label>
              <PasswordInput id="password-new" autoComplete="new-password" value={values.next} onChange={(event) => setValues({ ...values, next: event.target.value })} />
              <PasswordStrength password={values.next} />
              <FieldError message={errors.newPassword} />
            </div>
            <div className="space-y-2">
              <Label htmlFor="password-confirm">Confirme a nova senha</Label>
              <PasswordInput id="password-confirm" autoComplete="new-password" value={values.confirm} onChange={(event) => setValues({ ...values, confirm: event.target.value })} />
              <FieldError message={mismatch ? 'As senhas não conferem.' : undefined} />
            </div>
            <p className="text-sm text-muted-foreground">Ao trocar a senha, as sessões nos outros aparelhos são encerradas; esta continua aberta.</p>
            <div className="flex justify-end">
              <Button type="submit" disabled={!values.current || !values.next || values.confirm !== values.next || change.isPending}>
                {change.isPending && <LoaderCircle className="animate-spin" />} Trocar senha
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>
      <div className="h-4" />
      <TwoFactorCard />
      <div className="h-4" />
      <SocialLoginCard />
    </div>
  );
}

export interface SessionView {
  familyId: string;
  companyId: string;
  companyName: string;
  startedAt: string;
  lastUsedAt: string;
  expiresAt: string;
  userAgent: string | null;
  ip: string | null;
  current: boolean;
}

/** "Chrome no Windows" from the User-Agent. */
export function deviceOf(userAgent: string | null | undefined): { label: string; mobile: boolean } {
  const ua = userAgent ?? '';
  if (!ua) return { label: 'Aparelho desconhecido', mobile: false };
  const browser = /Edg\//.test(ua)
    ? 'Edge'
    : /OPR\/|Opera/.test(ua)
      ? 'Opera'
      : /Firefox\//.test(ua)
        ? 'Firefox'
        : /Chrome\//.test(ua)
          ? 'Chrome'
          : /Safari\//.test(ua)
            ? 'Safari'
            : null;
  const system = /Android/.test(ua)
    ? 'Android'
    : /iPhone|iPad|iOS/.test(ua)
      ? 'iOS'
      : /Windows/.test(ua)
        ? 'Windows'
        : /Mac OS X|Macintosh/.test(ua)
          ? 'macOS'
          : /Linux/.test(ua)
            ? 'Linux'
            : null;
  const mobile = /Mobile|Android|iPhone/.test(ua);
  if (!browser && !system) return { label: ua.length > 40 ? `${ua.slice(0, 40)}…` : ua, mobile };
  return { label: [browser, system].filter(Boolean).join(' no '), mobile };
}

export function SessionsPage() {
  const { company, user } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const sessions = useQuery({
    queryKey: ['auth-sessions', user?.id, company?.id],
    queryFn: ({ signal }) => api.get<SessionView[]>('/auth/sessions', undefined, { signal }),
  });
  const others = (sessions.data ?? []).filter((session) => !session.current);
  const end = (list: SessionView[], title: string) =>
    confirm({
      title,
      description: 'O aparelho precisará entrar de novo com e-mail e senha.',
      confirmLabel: 'Encerrar',
      destructive: true,
      action: async () => {
        for (const session of list) await api.delete(`/auth/sessions/${session.familyId}`);
        await queryClient.invalidateQueries({ queryKey: ['auth-sessions'] });
        toast.success(list.length > 1 ? 'Sessões encerradas.' : 'Sessão encerrada.');
      },
    });

  return (
    <div>
      <PageToolbar
        title="Sessões abertas"
        actions={
          others.length > 0 && (
            <Button variant="outline" onClick={() => end(others, 'Encerrar as outras sessões?')}>
              <LogOut /> Encerrar as outras
            </Button>
          )
        }
      />
      {sessions.isLoading && <Skeleton className="h-48" />}
      {sessions.isError && <FormAlert message={errorMessage(sessions.error)} />}
      <Card className="max-w-3xl">
        <CardContent className="divide-y p-0">
          {(sessions.data ?? []).map((session) => {
            const device = deviceOf(session.userAgent);
            const Icon = device.mobile ? Smartphone : Monitor;
            return (
              <div key={session.familyId} className="flex items-center gap-4 px-5 py-4" data-testid="session">
                <span className="flex size-10 shrink-0 items-center justify-center rounded-lg bg-muted text-muted-foreground">
                  <Icon className="size-5" />
                </span>
                <div className="min-w-0 grow">
                  <div className="flex flex-wrap items-center gap-2 font-medium text-foreground">
                    {device.label}
                    {session.current && (
                      <Badge variant="success">
                        Este aparelho
                      </Badge>
                    )}
                  </div>
                  <div className="text-xs text-muted-foreground">
                    {session.companyName}
                    {session.ip && ` · IP ${session.ip}`} · entrou em {formatDateTime(session.startedAt)} · último uso {formatDateTime(session.lastUsedAt)}
                  </div>
                </div>
                {!session.current && (
                  <Button variant="ghost" size="sm" onClick={() => end([session], 'Encerrar esta sessão?')}>
                    <LogOut /> Encerrar
                  </Button>
                )}
              </div>
            );
          })}
        </CardContent>
      </Card>
    </div>
  );
}
