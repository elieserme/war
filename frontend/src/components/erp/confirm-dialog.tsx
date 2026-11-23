import { createContext, ReactNode, useCallback, useContext, useRef, useState } from 'react';
import { LoaderCircle } from '@/components/icons';
import { errorMessage } from '@/api/client';
import {
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog';
import { Button } from '@/components/ui/button';

export interface ConfirmOptions {
  title: ReactNode;
  description?: ReactNode;
  confirmLabel?: string;
  destructive?: boolean;
  /** Runs with the dialog open (a spinner on the button); an error stays in the dialog. Without one, the answer only. */
  action?: () => Promise<unknown>;
}

const ConfirmContext = createContext<(options: ConfirmOptions) => Promise<boolean>>(async () => false);

/** confirm({...}) opens the dialog; true when the action ran. */
export const useConfirm = () => useContext(ConfirmContext);

export function ConfirmProvider({ children }: { children: ReactNode }) {
  const [options, setOptions] = useState<ConfirmOptions | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const resolver = useRef<((done: boolean) => void) | null>(null);

  const confirm = useCallback((next: ConfirmOptions) => {
    setError(null);
    setOptions(next);
    return new Promise<boolean>((resolve) => {
      resolver.current = resolve;
    });
  }, []);

  const close = (done: boolean) => {
    resolver.current?.(done);
    resolver.current = null;
    setOptions(null);
  };

  async function run() {
    if (!options) return;
    setBusy(true);
    setError(null);
    try {
      await options.action?.();
      close(true);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <ConfirmContext.Provider value={confirm}>
      {children}
      <AlertDialog open={!!options} onOpenChange={(open) => !open && !busy && close(false)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{options?.title}</AlertDialogTitle>
            {options?.description && <AlertDialogDescription>{options.description}</AlertDialogDescription>}
          </AlertDialogHeader>
          {error && <p className="rounded-md bg-destructive/10 px-3 py-2 text-sm text-destructive">{error}</p>}
          <AlertDialogFooter>
            <AlertDialogCancel disabled={busy}>Cancelar</AlertDialogCancel>
            <Button variant={options?.destructive ? 'destructive' : 'default'} onClick={run} disabled={busy}>
              {busy && <LoaderCircle className="size-4 animate-spin" />}
              {options?.confirmLabel ?? 'Confirmar'}
            </Button>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </ConfirmContext.Provider>
  );
}
