import type { ReactNode } from 'react';
import { AlertCircle, CheckCircle2, Info } from 'lucide-react';
import { Alert, AlertIcon, AlertTitle } from '@/components/ui/alert';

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
    <Alert variant={variant} appearance="light" close={!!onClose} onClose={onClose} role={variant === 'destructive' ? 'alert' : 'status'}>
      <AlertIcon>
        <Icon />
      </AlertIcon>
      <AlertTitle>{message}</AlertTitle>
    </Alert>
  );
}
