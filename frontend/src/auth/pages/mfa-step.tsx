/**
 * The second step of the signin (02 §5.6): after the password of an account with the second factor,
 * the code of the authenticator app, or one of the recovery codes (POST /auth/mfa/verify). The
 * challenge lasts 5 minutes; past it, back to the password.
 */
import { useState } from 'react';
import { LoaderCircle, ShieldCheck } from '@/components/icons';
import { ApiError, errorMessage } from '@/api/client';
import type { MfaChallenge } from '@/api/types';
import { useT } from '@/i18n/i18n';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { FormAlert } from '@/components/erp/form-alert';
import { useAuth } from '../auth-context';

export function MfaStep({
  challenge,
  remember,
  onDone,
  onBack,
}: {
  challenge: MfaChallenge;
  remember: boolean;
  onDone: () => void;
  onBack: () => void;
}) {
  const t = useT();
  const { verifyMfa } = useAuth();
  const [recovery, setRecovery] = useState(false);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const ready = recovery ? code.replace(/[\s-]/g, '').length === 10 : /^\d{6}$/.test(code.replace(/\s/g, ''));

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    if (!ready) return;
    setBusy(true);
    setError(null);
    try {
      await verifyMfa(challenge.challenge, code, remember);
      onDone();
    } catch (e) {
      const expired = e instanceof ApiError && (e.problem.code === 'token_expired' || e.problem.code === 'token_invalid');
      if (expired) {
        onBack();
        return;
      }
      setError(e instanceof ApiError && e.problem.code === 'invalid_code' ? t('auth.mfa.invalid') : errorMessage(e));
      setCode('');
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={submit} className="block w-full space-y-5" noValidate>
      <div className="space-y-1 pb-3 text-center">
        <ShieldCheck className="mx-auto mb-2 size-8 text-primary" />
        <h1 className="text-2xl font-semibold tracking-tight">{t('auth.mfa.title')}</h1>
        <p className="text-sm text-muted-foreground">{recovery ? t('auth.mfa.recoverySubtitle') : t('auth.mfa.subtitle')}</p>
      </div>

      <FormAlert message={error} onClose={() => setError(null)} />

      <div className="space-y-2">
        <Label htmlFor="mfa-code">{recovery ? t('auth.mfa.recoveryCode') : t('auth.mfa.code')}</Label>
        <Input
          id="mfa-code"
          autoFocus
          autoComplete="one-time-code"
          inputMode={recovery ? 'text' : 'numeric'}
          maxLength={recovery ? 11 : 6}
          placeholder={recovery ? 'xxxxx-xxxxx' : '000000'}
          className="text-center font-mono text-lg tracking-[0.3em]"
          value={code}
          onChange={(event) => setCode(recovery ? event.target.value : event.target.value.replace(/\D/g, ''))}
        />
      </div>

      <Button type="submit" className="w-full" disabled={!ready || busy}>
        {busy && <LoaderCircle className="size-4 animate-spin" />}
        {t('auth.mfa.submit')}
      </Button>

      <div className="flex flex-col items-center gap-2 text-sm">
        <button
          type="button"
          className="font-semibold text-foreground hover:text-primary"
          onClick={() => {
            setRecovery(!recovery);
            setCode('');
            setError(null);
          }}
        >
          {recovery ? t('auth.mfa.useApp') : t('auth.mfa.useRecovery')}
        </button>
        <button type="button" className="text-muted-foreground hover:text-primary" onClick={onBack}>
          {t('auth.mfa.back')}
        </button>
      </div>
    </form>
  );
}
