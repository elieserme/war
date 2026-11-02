import { useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { ArrowLeft, LoaderCircle, MailCheck, ShieldCheck } from 'lucide-react';
import { useForm } from 'react-hook-form';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { z } from 'zod';
import { ApiError } from '@/api/client';
import { useT } from '@/i18n/i18n';
import { applyApiErrors } from '@/lib/forms';
import { emailSchema, newPasswordSchema } from '@/shared/schemas';
import { Button } from '@/components/ui/button';
import { Form, FormControl, FormField, FormItem, FormLabel, FormMessage } from '@/components/ui/form';
import { Input } from '@/components/ui/input';
import { FormAlert } from '@/components/erp/form-alert';
import { PasswordInput, PasswordStrength } from '@/components/erp/password-input';
import { useAuth } from '../auth-context';

function BackToSignin() {
  const t = useT();
  return (
    <Button asChild variant="dim" className="w-full">
      <Link to="/auth/signin">
        <ArrowLeft className="size-3.5" /> {t('auth.backToSignin')}
      </Link>
    </Button>
  );
}

/** Esqueci a senha: only the e-mail → POST /auth/recover-password (always 202). */
export function ResetPasswordPage() {
  const t = useT();
  const navigate = useNavigate();
  const { requestPasswordReset } = useAuth();
  const [error, setError] = useState<string | null>(null);
  const form = useForm<{ email: string }>({
    resolver: zodResolver(z.object({ email: emailSchema })),
    defaultValues: { email: '' },
  });

  async function onSubmit({ email }: { email: string }) {
    setError(null);
    try {
      await requestPasswordReset(email);
      navigate(`/auth/reset-password/check-email?email=${encodeURIComponent(email.trim())}`);
    } catch (e) {
      setError(applyApiErrors(form, e));
    }
  }

  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(onSubmit)} className="block w-full space-y-5" noValidate>
        <div className="space-y-1 text-center">
          <h1 className="text-2xl font-semibold tracking-tight">{t('auth.reset.title')}</h1>
          <p className="text-sm text-muted-foreground">{t('auth.reset.subtitle')}</p>
        </div>
        <FormAlert message={error} onClose={() => setError(null)} />
        <FormField
          control={form.control}
          name="email"
          render={({ field }) => (
            <FormItem>
              <FormLabel>{t('auth.fields.email')}</FormLabel>
              <FormControl>
                <Input type="email" autoComplete="email" autoFocus placeholder={t('auth.fields.emailPlaceholder')} {...field} />
              </FormControl>
              <FormMessage />
            </FormItem>
          )}
        />
        <Button type="submit" className="w-full" disabled={form.formState.isSubmitting}>
          {form.formState.isSubmitting && <LoaderCircle className="size-4 animate-spin" />}
          {t('auth.reset.submit')}
        </Button>
        <BackToSignin />
      </form>
    </Form>
  );
}

/** Link enviado (template: auth/pages/extended/reset-password-check-email.tsx). */
export function ResetPasswordCheckEmailPage() {
  const t = useT();
  const [params] = useSearchParams();
  const email = params.get('email');
  return (
    <div className="space-y-5 text-center">
      <MailCheck className="mx-auto size-12 text-primary" />
      <h1 className="text-xl font-semibold text-mono">{t('auth.reset.checkEmail.title')}</h1>
      <p className="text-sm text-secondary-foreground">
        {email ? t('auth.reset.checkEmail.toEmail', { email }) : t('auth.reset.checkEmail.generic')}
      </p>
      <p className="text-xs text-muted-foreground">{t('auth.reset.checkEmail.hint')}</p>
      <div className="space-y-2">
        <Button asChild variant="outline" className="w-full">
          <Link to="/auth/reset-password">{t('auth.reset.checkEmail.again')}</Link>
        </Button>
        <BackToSignin />
      </div>
    </div>
  );
}

const newPassword = newPasswordSchema();
type NewPassword = z.infer<typeof newPassword>;

/** Nova senha: the token of the e-mail (?token=) → POST /auth/reset-password. */
export function ChangePasswordPage() {
  const t = useT();
  const navigate = useNavigate();
  const [params] = useSearchParams();
  const token = params.get('token') ?? '';
  const { resetPassword } = useAuth();
  const [error, setError] = useState<string | null>(token ? null : t('auth.change.noToken'));
  const form = useForm<NewPassword>({
    resolver: zodResolver(newPassword),
    defaultValues: { password: '', confirmation: '' },
  });

  async function onSubmit(values: NewPassword) {
    setError(null);
    try {
      await resetPassword(token, values.password);
      navigate('/auth/reset-password/changed', { replace: true });
    } catch (e) {
      // An expired or used token: a 4xx without fields
      if (e instanceof ApiError && e.status !== 422) setError(t('auth.change.invalidToken'));
      else setError(applyApiErrors(form, e, { newPassword: 'password' }));
    }
  }

  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(onSubmit)} className="block w-full space-y-5" noValidate>
        <div className="space-y-1 text-center">
          <h1 className="text-2xl font-semibold tracking-tight">{t('auth.change.title')}</h1>
          <p className="text-sm text-muted-foreground">{t('auth.change.subtitle')}</p>
        </div>
        <FormAlert message={error} />
        <FormField
          control={form.control}
          name="password"
          render={({ field }) => (
            <FormItem>
              <FormLabel>{t('auth.fields.newPassword')}</FormLabel>
              <FormControl>
                <PasswordInput autoComplete="new-password" autoFocus disabled={!token} {...field} />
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
                <PasswordInput autoComplete="new-password" disabled={!token} {...field} />
              </FormControl>
              <FormMessage />
            </FormItem>
          )}
        />
        <p className="text-xs text-muted-foreground">{t('auth.password.rule')}</p>
        <Button type="submit" className="w-full" disabled={!token || form.formState.isSubmitting}>
          {form.formState.isSubmitting && <LoaderCircle className="size-4 animate-spin" />}
          {t('auth.change.submit')}
        </Button>
        {!token && (
          <Button asChild variant="outline" className="w-full">
            <Link to="/auth/reset-password">{t('auth.reset.checkEmail.again')}</Link>
          </Button>
        )}
        <BackToSignin />
      </form>
    </Form>
  );
}

/** Senha alterada (template: auth/pages/extended/reset-password-changed.tsx). */
export function ResetPasswordChangedPage() {
  const t = useT();
  return (
    <div className="space-y-5 text-center">
      <ShieldCheck className="mx-auto size-12 text-green-500" />
      <h1 className="text-xl font-semibold text-mono">{t('auth.changed.title')}</h1>
      <p className="text-sm text-secondary-foreground">{t('auth.changed.subtitle')}</p>
      <Button asChild className="w-full">
        <Link to="/auth/signin?reset=1">{t('auth.changed.signin')}</Link>
      </Button>
    </div>
  );
}
