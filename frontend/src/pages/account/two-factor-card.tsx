/**
 * The second factor of the user (02 §5.6), in Minha conta > Segurança: turned on with the QR code
 * of an authenticator app and a code of it (POST /auth/mfa/setup, /auth/mfa/enable), which answers
 * the 10 recovery codes, shown only then; new codes and off with a code (/auth/mfa/recovery-codes,
 * /auth/mfa/disable). Turning it on ends the sessions on the other devices.
 */
import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Copy, Download, LoaderCircle, ShieldCheck, ShieldOff } from '@/components/icons';
import QRCode from 'qrcode';
import { toast } from 'sonner';
import { api, ApiError, errorMessage } from '@/api/client';
import type { MfaSetup, MfaStatus } from '@/api/types';
import { useAuth } from '@/auth/auth-context';
import { formatDateTime } from '@/shared/format';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Checkbox } from '@/components/ui/checkbox';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Skeleton } from '@/components/ui/skeleton';
import { FormAlert } from '@/components/erp/form-alert';

const STATUS_KEY = ['auth-mfa'];

function codeError(error: unknown): string | null {
  if (!error) return null;
  if (error instanceof ApiError && error.status === 422) return 'Código inválido ou já usado. Confira o horário do celular e tente o próximo código.';
  return errorMessage(error);
}

/** A code of the app (6 digits) or, when recovery is allowed, a recovery code (xxxxx-xxxxx). */
function CodeInput({ value, onChange, recovery = false }: { value: string; onChange: (value: string) => void; recovery?: boolean }) {
  return (
    <div className="space-y-2">
      <Label htmlFor="mfa-code">{recovery ? 'Código do aplicativo ou de recuperação' : 'Código do aplicativo'}</Label>
      <Input
        id="mfa-code"
        autoFocus
        autoComplete="one-time-code"
        inputMode={recovery ? 'text' : 'numeric'}
        maxLength={recovery ? 11 : 6}
        placeholder={recovery ? '000000 ou xxxxx-xxxxx' : '000000'}
        className="text-center font-mono text-lg tracking-[0.2em]"
        value={value}
        onChange={(event) => onChange(recovery ? event.target.value : event.target.value.replace(/\D/g, ''))}
      />
    </div>
  );
}

function validCode(code: string, recovery: boolean): boolean {
  const compact = code.replace(/[\s-]/g, '');
  return /^\d{6}$/.test(compact) || (recovery && compact.length === 10);
}

/** The recovery codes, shown once: to copy or download, and confirm they are kept. */
function RecoveryCodes({ codes, onDone }: { codes: string[]; onDone: () => void }) {
  const [kept, setKept] = useState(false);
  const text = codes.join('\n');
  return (
    <>
      <DialogHeader>
        <DialogTitle>Guarde os códigos de recuperação</DialogTitle>
        <DialogDescription>
          Se você perder o celular, cada código entra uma vez no lugar do código do aplicativo. Eles não serão mostrados de novo.
        </DialogDescription>
      </DialogHeader>
      <ul className="grid grid-cols-2 gap-2 rounded-lg border border-border bg-muted/40 p-4 font-mono text-sm" aria-label="Códigos de recuperação">
        {codes.map((code) => (
          <li key={code} className="text-center">
            {code}
          </li>
        ))}
      </ul>
      <div className="flex gap-2">
        <Button
          type="button"
          variant="outline"
          className="flex-1"
          onClick={() => {
            void navigator.clipboard.writeText(text).then(() => toast.success('Códigos copiados.'));
          }}
        >
          <Copy /> Copiar
        </Button>
        <Button
          type="button"
          variant="outline"
          className="flex-1"
          onClick={() => {
            const link = document.createElement('a');
            link.href = URL.createObjectURL(new Blob([text + '\n'], { type: 'text/plain' }));
            link.download = 'codigos-de-recuperacao.txt';
            link.click();
            URL.revokeObjectURL(link.href);
          }}
        >
          <Download /> Baixar
        </Button>
      </div>
      <label className="flex cursor-pointer items-center gap-2 text-sm">
        <Checkbox checked={kept} onCheckedChange={(checked) => setKept(checked === true)} />
        Guardei os códigos em lugar seguro
      </label>
      <DialogFooter>
        <Button type="button" disabled={!kept} onClick={onDone}>
          Concluir
        </Button>
      </DialogFooter>
    </>
  );
}

/** Turning it on: the QR code, the secret to type, a code of the app; then the recovery codes. */
function EnableDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const queryClient = useQueryClient();
  const { reload } = useAuth();
  const [qr, setQr] = useState<string | null>(null);
  const [code, setCode] = useState('');
  const [codes, setCodes] = useState<string[] | null>(null);
  const setup = useMutation({ onError: () => undefined, mutationFn: () => api.post<MfaSetup>('/auth/mfa/setup', {}) });
  const enable = useMutation({
    onError: () => undefined,
    mutationFn: () => api.post<{ recoveryCodes: string[] }>('/auth/mfa/enable', { code }),
    onSuccess: (answer) => {
      setCodes(answer.recoveryCodes);
      queryClient.invalidateQueries({ queryKey: STATUS_KEY });
      queryClient.invalidateQueries({ queryKey: ['auth-sessions'] });
      void reload().catch(() => {});
    },
  });
  const { mutate: start, reset: resetSetup } = setup;
  const { reset: resetEnable } = enable;

  useEffect(() => {
    if (!open) return;
    setCode('');
    setCodes(null);
    setQr(null);
    resetEnable();
    start(undefined, { onSuccess: (answer) => void QRCode.toDataURL(answer.otpauthUrl, { margin: 1, width: 200 }).then(setQr) });
    return () => resetSetup();
  }, [open, start, resetSetup, resetEnable]);

  const secret = setup.data?.secret.replace(/(.{4})/g, '$1 ').trim();

  return (
    <Dialog open={open} onOpenChange={(next) => !next && !codes && onClose()}>
      <DialogContent className="sm:max-w-md" onInteractOutside={(event) => codes && event.preventDefault()}>
        {codes ? (
          <RecoveryCodes
            codes={codes}
            onDone={() => {
              toast.success('Verificação em duas etapas ativada. As sessões nos outros aparelhos foram encerradas.');
              onClose();
            }}
          />
        ) : (
          <form
            className="space-y-4"
            onSubmit={(event) => {
              event.preventDefault();
              if (validCode(code, false)) enable.mutate();
            }}
            noValidate
          >
            <DialogHeader>
              <DialogTitle>Ativar a verificação em duas etapas</DialogTitle>
              <DialogDescription>
                Leia o QR code com um aplicativo autenticador (Google Authenticator, Microsoft Authenticator, 1Password...) e digite o código que ele mostra.
              </DialogDescription>
            </DialogHeader>
            {setup.error && <FormAlert message={errorMessage(setup.error)} />}
            <div className="flex flex-col items-center gap-2">
              {qr ? <img src={qr} alt="QR code para o aplicativo autenticador" className="size-48 rounded-md border border-border" /> : <Skeleton className="size-48" />}
              {secret && (
                <p className="text-center text-xs text-muted-foreground">
                  Sem câmera? Digite a chave: <span className="font-mono text-foreground select-all">{secret}</span>
                </p>
              )}
            </div>
            <FormAlert message={codeError(enable.error)} />
            <CodeInput value={code} onChange={setCode} />
            <DialogFooter>
              <Button type="button" variant="outline" onClick={onClose}>
                Cancelar
              </Button>
              <Button type="submit" disabled={!setup.data || !validCode(code, false) || enable.isPending}>
                {enable.isPending && <LoaderCircle className="animate-spin" />} Ativar
              </Button>
            </DialogFooter>
          </form>
        )}
      </DialogContent>
    </Dialog>
  );
}

/** New recovery codes (a code of the app) or off (a code of the app or a recovery code). */
function CodeDialog({ action, onClose }: { action: 'codes' | 'disable' | null; onClose: () => void }) {
  const queryClient = useQueryClient();
  const { reload } = useAuth();
  const [code, setCode] = useState('');
  const [codes, setCodes] = useState<string[] | null>(null);
  const recovery = action === 'disable';
  const run = useMutation({
    onError: () => undefined,
    mutationFn: async (): Promise<{ recoveryCodes: string[] } | null> => {
      if (action !== 'disable') return api.post<{ recoveryCodes: string[] }>('/auth/mfa/recovery-codes', { code });
      await api.post('/auth/mfa/disable', { code });
      return null;
    },
    onSuccess: (answer) => {
      queryClient.invalidateQueries({ queryKey: STATUS_KEY });
      if (action === 'disable') {
        void reload().catch(() => {});
        toast.success('Verificação em duas etapas desativada.');
        onClose();
      } else if (answer) {
        setCodes(answer.recoveryCodes);
      }
    },
  });
  const { reset } = run;
  useEffect(() => {
    setCode('');
    setCodes(null);
    reset();
  }, [action, reset]);

  return (
    <Dialog open={action !== null} onOpenChange={(next) => !next && !codes && onClose()}>
      <DialogContent className="sm:max-w-md" onInteractOutside={(event) => codes && event.preventDefault()}>
        {codes ? (
          <RecoveryCodes
            codes={codes}
            onDone={() => {
              toast.success('Novos códigos de recuperação gerados; os antigos não valem mais.');
              onClose();
            }}
          />
        ) : (
          <form
            className="space-y-4"
            onSubmit={(event) => {
              event.preventDefault();
              if (validCode(code, recovery)) run.mutate();
            }}
            noValidate
          >
            <DialogHeader>
              <DialogTitle>{recovery ? 'Desativar a verificação em duas etapas' : 'Gerar novos códigos de recuperação'}</DialogTitle>
              <DialogDescription>
                {recovery
                  ? 'Confirme com o código do aplicativo ou um código de recuperação. Depois, basta a senha para entrar.'
                  : 'Confirme com o código do aplicativo. Os códigos de recuperação atuais deixam de valer.'}
              </DialogDescription>
            </DialogHeader>
            <FormAlert message={codeError(run.error)} />
            <CodeInput value={code} onChange={setCode} recovery={recovery} />
            <DialogFooter>
              <Button type="button" variant="outline" onClick={onClose}>
                Cancelar
              </Button>
              <Button type="submit" variant={recovery ? 'destructive' : 'default'} disabled={!validCode(code, recovery) || run.isPending}>
                {run.isPending && <LoaderCircle className="animate-spin" />} {recovery ? 'Desativar' : 'Gerar códigos'}
              </Button>
            </DialogFooter>
          </form>
        )}
      </DialogContent>
    </Dialog>
  );
}

export function TwoFactorCard() {
  const status = useQuery({ queryKey: STATUS_KEY, queryFn: () => api.get<MfaStatus>('/auth/mfa') });
  const [enabling, setEnabling] = useState(false);
  const [action, setAction] = useState<'codes' | 'disable' | null>(null);
  const on = status.data?.enabled === true;
  const left = status.data?.recoveryCodesLeft ?? 0;

  return (
    <Card className="max-w-2xl">
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <ShieldCheck className="size-4.5 text-primary" /> Verificação em duas etapas
          {on && <Badge variant="success">Ativa</Badge>}
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        {status.isPending ? (
          <Skeleton className="h-16" />
        ) : status.error ? (
          <FormAlert message={errorMessage(status.error)} />
        ) : on ? (
          <>
            <p className="text-sm text-muted-foreground">
              Ao entrar, além da senha, é pedido o código do aplicativo autenticador. Ativa desde {formatDateTime(status.data.enabledAt)}.
            </p>
            <p className={left <= 3 ? 'text-sm font-medium text-amber-700 dark:text-amber-400' : 'text-sm text-muted-foreground'}>
              {left === 1 ? 'Resta 1 código de recuperação.' : `Restam ${left} códigos de recuperação.`}
              {left <= 3 && ' Gere novos códigos para não ficar sem acesso se perder o celular.'}
            </p>
            <div className="flex flex-wrap justify-end gap-2">
              <Button variant="outline" onClick={() => setAction('codes')}>
                Gerar novos códigos
              </Button>
              <Button variant="outline" className="text-destructive" onClick={() => setAction('disable')}>
                <ShieldOff /> Desativar
              </Button>
            </div>
          </>
        ) : (
          <>
            <p className="text-sm text-muted-foreground">
              Proteja a conta mesmo que alguém descubra a sua senha: ao entrar, também será pedido o código de 6 dígitos de um aplicativo autenticador no seu celular.
            </p>
            <div className="flex justify-end">
              <Button onClick={() => setEnabling(true)}>
                <ShieldCheck /> Ativar
              </Button>
            </div>
          </>
        )}
      </CardContent>
      <EnableDialog open={enabling} onClose={() => setEnabling(false)} />
      <CodeDialog action={action} onClose={() => setAction(null)} />
    </Card>
  );
}
