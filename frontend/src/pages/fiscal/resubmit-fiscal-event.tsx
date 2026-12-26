import { useQueryClient, type QueryKey } from '@tanstack/react-query';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { FiscalEvent } from '@/api/fiscal';
import { useAuth } from '@/auth/auth-context';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { RefreshCw } from '@/components/icons';
import { Button } from '@/components/ui/button';

export function ResubmitFiscalEvent({ event, queryKey }: { event: FiscalEvent; queryKey: QueryKey }) {
  const { can } = useAuth();
  const confirm = useConfirm();
  const client = useQueryClient();
  if (event.status !== 'pending' || !can('fiscal.issue')) return null;

  const correction = event.kind === 'correction';
  const label = correction ? 'Reenviar correção' : 'Reenviar inutilização';
  const subject = correction
    ? `a carta de correção nº ${event.sequence}`
    : `a inutilização de ${event.model === 'nfce' ? 'NFC-e' : 'NF-e'} da série ${event.series}, números ${event.start} a ${event.end}`;
  const environment = event.environment === 'producao' ? 'produção' : 'homologação';

  const resubmit = () => confirm({
    title: `${label}?`,
    description: `A SEFAZ receberá novamente ${subject} em ${environment}. O reenvio mantém a numeração original.`,
    confirmLabel: 'Confirmar reenvio',
    action: async () => {
      try {
        // Refresh can transmit to SEFAZ. Only an explicit action may send this POST.
        const result = await api.post<FiscalEvent>(`/fiscal-events/${event.id}/refresh`);
        if (result.status === 'registered') toast.success(correction ? 'Carta de correção registrada.' : 'Numeração inutilizada.');
        else if (result.status === 'pending') toast.info('O evento ainda está em processamento.');
        else toast.error(result.messages[0]?.description || (result.status === 'rejected' ? 'Evento rejeitado.' : 'Erro ao processar o evento.'));
      } finally {
        // A lost response can still leave a registered event on the server.
        await client.invalidateQueries({ queryKey, exact: true });
      }
    },
  });

  return (
    <Button type="button" size="sm" variant="outline" onClick={resubmit}>
      <RefreshCw /> {label}
    </Button>
  );
}
