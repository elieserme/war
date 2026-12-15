import { useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { LoaderCircle } from '@/components/icons';
import { useForm } from 'react-hook-form';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { z } from 'zod';
import { useT } from '@/i18n/i18n';
import { errorMessage } from '@/api/client';
import { applyApiErrors } from '@/lib/forms';
import { emailSchema } from '@/shared/schemas';
import type { MfaChallenge } from '@/api/types';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Form, FormControl, FormField, FormItem, FormLabel, FormMessage } from '@/components/ui/form';
import { Input } from '@/components/ui/input';
import { FormAlert } from '@/components/erp/form-alert';
import { PasswordInput } from '@/components/erp/password-input';
import { useAuth } from '../auth-context';
import { safeNext } from '../next';
import { SocialButtons, type SocialToken } from '../social';
import { MfaStep } from './mfa-step';

const schema = z.object({
  email: emailSchema,
  password: z.string().min(1, 'Informe a senha.'),
  remember: z.boolean(),
});

type Values = z.infer<typeof schema>;

/** Entrar. */
export function SignInPage() {
  const t = useT();
  const { login, loginWithSocial } = useAuth();
  const navigate = useNavigate();
  const [params] = useSearchParams();
  const [error, setError] = useState<string | null>(null);
  // The password was right; the account asks for the code of the second factor
  const [challenge, setChallenge] = useState<MfaChallenge | null>(null);
  // Entering with Google or Apple (the token is on its way to the API)
  const [social, setSocial] = useState(false);
  const notice = params.get('expired')
    ? t('auth.signin.expired')
    : params.get('reset')
      ? t('auth.signin.passwordChanged')
      : null;

  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: { email: params.get('email') ?? '', password: '', remember: true },
  });

  async function onSubmit(values: Values) {
    setError(null);
    try {
      const mfa = await login(values.email, values.password, values.remember);
      if (mfa) {
        setChallenge(mfa);
        return;
      }
      navigate(safeNext(params.get('next')), { replace: true });
    } catch (e) {
      setError(applyApiErrors(form, e));
    }
  }

  async function onSocial(token: SocialToken) {
    setError(null);
    setSocial(true);
    try {
      const mfa = await loginWithSocial(token, form.getValues('remember'));
      if (mfa) {
        setChallenge(mfa);
        return;
      }
      navigate(safeNext(params.get('next')), { replace: true });
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setSocial(false);
    }
  }

  const busy = form.formState.isSubmitting || social;

  if (challenge) {
    return (
      <MfaStep
        challenge={challenge}
        remember={form.getValues('remember')}
        onDone={() => navigate(safeNext(params.get('next')), { replace: true })}
        onBack={() => {
          setChallenge(null);
          form.setValue('password', '');
        }}
      />
    );
  }

  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(onSubmit)} className="block w-full space-y-5" noValidate>
        <div className="space-y-1 pb-3 text-center">
          <h1 className="text-2xl font-semibold tracking-tight">{t('auth.signin.title')}</h1>
          <p className="text-sm text-muted-foreground">{t('auth.signin.subtitle')}</p>
        </div>

        <FormAlert message={notice} variant={params.get('reset') ? 'success' : 'info'} />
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

        <FormField
          control={form.control}
          name="password"
          render={({ field }) => (
            <FormItem>
              <div className="flex items-center justify-between gap-2.5">
                <FormLabel>{t('auth.fields.password')}</FormLabel>
                <Link to="/auth/reset-password" className="text-sm font-semibold text-foreground hover:text-primary">
                  {t('auth.signin.forgot')}
                </Link>
              </div>
              <FormControl>
                <PasswordInput autoComplete="current-password" placeholder={t('auth.fields.passwordPlaceholder')} {...field} />
              </FormControl>
              <FormMessage />
            </FormItem>
          )}
        />

        <FormField
          control={form.control}
          name="remember"
          render={({ field }) => (
            <FormItem className="flex items-center gap-2">
              <FormControl>
                <Checkbox checked={field.value} onCheckedChange={(checked) => field.onChange(checked === true)} />
              </FormControl>
              <FormLabel className="cursor-pointer text-sm font-normal">{t('auth.signin.remember')}</FormLabel>
            </FormItem>
          )}
        />

        <Button type="submit" className="w-full" disabled={busy}>
          {busy && <LoaderCircle className="size-4 animate-spin" />}
          {t('auth.signin.submit')}
        </Button>

        <SocialButtons disabled={busy} onToken={(token) => void onSocial(token)} onError={setError} />

        <div className="text-center text-sm text-muted-foreground">
          {t('auth.signin.noAccount')}{' '}
          <Link
            to={params.get('email') ? `/auth/signup?email=${encodeURIComponent(params.get('email')!)}` : '/auth/signup'}
            className="text-sm font-semibold text-foreground hover:text-primary"
          >
            {t('auth.signin.signup')}
          </Link>
        </div>
      </form>
    </Form>
  );
}
