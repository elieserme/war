import { useCallback, useEffect, useRef, useState } from 'react';
import { useBlocker } from 'react-router-dom';
import { useConfirm } from '@/components/erp/confirm-dialog';

/**
 * A form with changes not saved asks before it is left: a dialog when the app goes to another
 * page (a change of the query string or of the hash only is not leaving), the dialog of the
 * browser when the tab is closed or reloaded. allowLeave() lets the navigation after a save go.
 */
export function useUnsavedChanges(dirty: boolean) {
  const confirm = useConfirm();
  const leaving = useRef(false);
  const blocker = useBlocker(({ currentLocation, nextLocation }) => dirty && !leaving.current && currentLocation.pathname !== nextLocation.pathname);

  useEffect(() => {
    if (blocker.state !== 'blocked') return;
    confirm({
      title: 'Sair sem salvar?',
      description: 'As alterações deste formulário ainda não foram salvas e serão perdidas.',
      confirmLabel: 'Sair sem salvar',
      destructive: true,
    }).then((leave) => (leave ? blocker.proceed() : blocker.reset()));
  }, [blocker, confirm]);

  useEffect(() => {
    if (!dirty) return;
    const warn = (event: BeforeUnloadEvent) => {
      if (leaving.current) return;
      event.preventDefault();
      event.returnValue = '';
    };
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [dirty]);

  return {
    allowLeave: useCallback(() => {
      leaving.current = true;
    }, []),
  };
}

/** Whether a draft differs from what it was when it first had a value (new, or as loaded). */
export function useDraftChanged(draft: unknown) {
  const [baseline, setBaseline] = useState<string | null>(null);
  const current = draft == null ? null : JSON.stringify(draft);
  useEffect(() => {
    if (baseline === null && current !== null) setBaseline(current);
  }, [baseline, current]);
  return baseline !== null && current !== null && current !== baseline;
}
