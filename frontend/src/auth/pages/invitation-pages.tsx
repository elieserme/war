import { useEffect, useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { Building2, Check, LoaderCircle, MailX } from '@/components/icons';
import { useForm } from 'react-hook-form';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { z } from 'zod';
import { errorMessage } from '@/api/client';
import type { InvitationPreview, MfaChallenge } from '@/api/types';
import { useT } from '@/i18n/i18n';
import { applyApiErrors } from '@/lib/forms';
import { cn } from '@/lib/utils';
import { formatCnpj } from '@/shared/documents';
import { formatDateTime } from '@/shared/format';
import { roleLabel } from '@/shared/labels';
import { newPasswordSchema } from '@/shared/schemas';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Form, FormControl, FormField, FormItem, FormLabel, FormMessage } from '@/components/ui/form';
import { Input } from '@/components/ui/input';
import { Skeleton } from '@/components/ui/skeleton';
import { FormAlert } from '@/components/erp/form-alert';
import { PasswordInput, PasswordStrength } from '@/components/erp/password-input';
import { useAuth } from '../auth-context';
import { MfaStep } from './mfa-step';

type Mode = 'new' | 'signedIn' | 'password';

interface Values {
  name: string;
  password: string;
  confirmation: string;
}

function schemaFor(mode: Mode, email: string) {
  if (mode === 'new') {
    return z
      .object({ name: z.string().trim().min(1, 'Informe seu nome.').max(255) })
      .and(newPasswordSchema(() => email));
  }
  if (mode === 'password') return z.object({ password: z.string().min(1, 'Informe sua senha.') });
  return z.object({});
}

/** Aceitar convite (?token=): the company of the invitation; a name and password when new. */
export function AcceptInvitationPage() {
  const t = useT();
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const { status, user, previewInvitation } = useAuth();
  const [preview, setPreview] = useState<InvitationPreview | null>(null);
  const [loadError, setLoadError] = useState<string | null>(token ? null : t('auth.invite.invalid'));

  useEffect(() => {
    if (!token) return;
    previewInvitation(token)
      .then(setPreview)
      .catch((e) => setLoadError(errorMessage(e, t('auth.invite.invalid'))));
  }, [token, previewInvitation, t]);

  if (loadError) {
    return (
      <div className="space-y-5 text-center">
        <MailX className="mx-auto size-12 text-muted-foreground" />
        <h1 className="text-xl font-semibold text-foreground">{t('auth.invite.unavailable')}</h1>
        <p className="text-sm text-muted-foreground">{loadError}</p>
        <Button asChild variant="outline" className="w-full">
          <Link to="/auth/signin">{t('auth.backToSignin')}</Link>
        </Button>
      </div>
    );
  }

  if (!preview || status === 'loading') {
    return (
      <div className="space-y-4">
        <Skeleton className="mx-auto h-7 w-2/3" />
        <Skeleton className="h-16 w-full" />
        <Skeleton className="h-9 w-full" />
      </div>
    );
  }

  const mode: Mode = !preview.hasAccount
    ? 'new'
    : status === 'signedIn' && user?.email.toLowerCase() === preview.email.toLowerCase()
      ? 'signedIn'
      : 'password';
  // The form is made for its mode (the resolver of useForm is read once)
  return <AcceptInvitationForm key={mode} token={token} preview={preview} mode={mode} />;
}

function AcceptInvitationForm({ token, preview, mode }: { token: string; preview: InvitationPreview; mode: Mode }) {
  const t = useT();
  const navigate = useNavigate();
  const { user, acceptInvitation } = useAuth();
  const [error, setError] = useState<string | null>(null);
  // Joined already; the account has the second factor, whose code signs in
  const [challenge, setChallenge] = useState<MfaChallenge | null>(null);

  const form = useForm<Values>({
    resolver: zodResolver(schemaFor(mode, preview.email) as unknown as z.ZodType<Values, Values>),
    defaultValues: { name: '', password: '', confirmation: '' },
  });

  async function onSubmit(values: Values) {
    setError(null);
    try {
      const mfa = await acceptInvitation(
        token,
        mode === 'new' ? { name: values.name.trim(), password: values.password } : mode === 'password' ? { password: values.password } : {},
      );
      if (mfa) {
        setChallenge(mfa);
        return;
      }
      navigate('/', { replace: true });
    } catch (e) {
      setError(applyApiErrors(form, e));
    }
  }

  if (challenge) {
    return (
      <MfaStep
        challenge={challenge}
        remember
        onDone={() => navigate('/', { replace: true })}
        onBack={() => navigate(`/auth/signin?email=${encodeURIComponent(preview.email)}`, { replace: true })}
      />
    );
  }

  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(onSubmit)} className="block w-full space-y-5" noValidate>
        <div className="space-y-1 text-center">
          <h1 className="text-2xl font-semibold tracking-tight">{t('auth.invite.title')}</h1>
          <p className="text-sm text-muted-foreground">{t('auth.invite.subtitle', { company: preview.companyName })}</p>
        </div>

        <div className="flex items-center gap-3 rounded-lg border border-border p-3">
          <span className="flex size-10 items-center justify-center rounded-lg bg-primary/10 text-primary">
            <Building2 className="size-5" />
          </span>
          <div className="min-w-0">
            <div className="truncate font-medium text-foreground">{preview.companyName}</div>
            <div className="truncate text-xs text-muted-foreground">
              {preview.email} · {t('auth.invite.expires', { date: formatDateTime(preview.expiresAt) })}
            </div>
          </div>
        </div>

        <FormAlert message={error} onClose={() => setError(null)} />

        {mode === 'new' && (
          <>
            <FormField
              control={form.control}
              name="name"
              render={({ field }) => (
                <FormItem>
                  <FormLabel>{t('auth.signup.fields.name')}</FormLabel>
                  <FormControl>
                    <Input autoComplete="name" autoFocus {...field} />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            <FormField
              control={form.control}
              name="password"
              render={({ field }) => (
                <FormItem>
                  <FormLabel>{t('auth.invite.createPassword')}</FormLabel>
                  <FormControl>
                    <PasswordInput autoComplete="new-password" {...field} />
                  </FormControl>
                  <PasswordStrength password={field.value} />
                  <FormMessage />
                </FormItem>
              )}
            />
            <FormField
              control={form.control}
              name="confirmation"
              render={({ field }) => (
                <FormItem>
                  <FormLabel>{t('auth.fields.confirmation')}</FormLabel>
                  <FormControl>
                    <PasswordInput autoComplete="new-password" {...field} />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            <p className="text-xs text-muted-foreground">{t('auth.password.rule')}</p>
          </>
        )}

        {mode === 'password' && (
          <FormField
            control={form.control}
            name="password"
            render={({ field }) => (
              <FormItem>
                <FormLabel>{t('auth.invite.currentPassword', { email: preview.email })}</FormLabel>
                <FormControl>
                  <PasswordInput autoComplete="current-password" autoFocus {...field} />
                </FormControl>
                <FormMessage />
              </FormItem>
            )}
          />
        )}

        {mode === 'signedIn' && <p className="text-sm text-muted-foreground">{t('auth.invite.signedIn', { name: user?.name ?? '' })}</p>}

        <Button type="submit" className="w-full" disabled={form.formState.isSubmitting}>
          {form.formState.isSubmitting && <LoaderCircle className="size-4 animate-spin" />}
          {t('auth.invite.submit')}
        </Button>
      </form>
    </Form>
  );
}

/** Selecionar empresa: the companies of the user. */
export function SelectCompanyPage() {
  const t = useT();
  const navigate = useNavigate();
  const { companies, company, switchCompany } = useAuth();
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function choose(tenantId: string) {
    if (tenantId === company?.id) {
      navigate('/');
      return;
    }
    setError(null);
    setBusy(tenantId);
    try {
      await switchCompany(tenantId);
      navigate('/', { replace: true });
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  return (
    <div className="space-y-5">
      <div className="space-y-1 text-center">
        <h1 className="text-2xl font-semibold tracking-tight">{t('auth.selectCompany.title')}</h1>
        <p className="text-sm text-muted-foreground">{t('auth.selectCompany.subtitle')}</p>
      </div>
      <FormAlert message={error} onClose={() => setError(null)} />
      <ul className="space-y-2.5">
        {companies.map((access) => {
          const current = access.tenantId === company?.id;
          return (
            <li key={access.tenantId}>
              <button
                type="button"
                onClick={() => choose(access.tenantId)}
                disabled={busy !== null}
                className={cn(
                  'flex w-full items-center gap-3 rounded-lg border p-3 text-start transition-colors hover:border-primary hover:bg-accent/50 focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none',
                  current ? 'border-primary bg-primary/5' : 'border-border',
                )}
              >
                <span className="flex size-10 shrink-0 items-center justify-center rounded-lg bg-primary/10 text-primary">
                  {busy === access.tenantId ? <LoaderCircle className="size-5 animate-spin" /> : <Building2 className="size-5" />}
                </span>
                <span className="min-w-0 grow">
                  <span className="block truncate font-medium text-foreground">{access.tradeName}</span>
                  <span className="block truncate text-xs text-muted-foreground">
                    {formatCnpj(access.cnpj)} · {access.roles.map((role) => roleLabel(role)).join(', ')}
                  </span>
                </span>
                {current && (
                  <Badge variant="primary">
                    <Check className="size-3" /> {t('auth.selectCompany.current')}
                  </Badge>
                )}
              </button>
            </li>
          );
        })}
      </ul>
      <Button asChild variant="ghost" className="w-full">
        <Link to="/">{t('common.cancel')}</Link>
      </Button>
    </div>
  );
}
