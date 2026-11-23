import type { ReactNode } from 'react';
import { AlertCircle, CheckCircle2, Info, X } from '@/components/icons';
import { Alert, AlertTitle } from '@/components/ui/alert';
import { Button } from '@/components/ui/button';

/** The message above a form: an error of the API, a success, a notice. */
export function FormAlert({
  message,
  variant = 'destructive',
  onClose,
}: {
  message: ReactNode;
  variant?: 'destructive' | 'success' | 'info';
  onClose?: () => void;
}) {
  if (!message) return null;
  const Icon = variant === 'destructive' ? AlertCircle : variant === 'success' ? CheckCircle2 : Info;
  return (
    <Alert variant={variant} role={variant === 'destructive' ? 'alert' : 'status'} className={onClose ? 'pe-10' : undefined}>
      <Icon />
      <AlertTitle className="line-clamp-none leading-normal font-normal">{message}</AlertTitle>
      {onClose && (
        <Button type="button" variant="ghost" size="icon-xs" className="absolute end-2 top-2.5" onClick={onClose} aria-label="Fechar">
          <X />
        </Button>
      )}
    </Alert>
  );
}
