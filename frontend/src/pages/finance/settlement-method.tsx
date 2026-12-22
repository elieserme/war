import { usePaymentMethods } from '@/api/sales';
import { useAuth } from '@/auth/auth-context';
import { Label } from '@/components/ui/label';

export function SettlementMethod({accountId, value, disabled, change}: {
  accountId: string; value: string; disabled: boolean; change: (value: string) => void;
}) {
  const { can } = useAuth();
  const permitted = can('payment_methods.read');
  const methods = usePaymentMethods(permitted && !!accountId);
  if (!permitted) return null;
  const options = methods.data?.filter((method) => method.active && (!method.financialAccountId || method.financialAccountId === accountId));
  return (
    <div className="space-y-2">
      <Label htmlFor="settle-method">Forma de pagamento</Label>
      <select className="h-10 w-full rounded-md border bg-background px-2" id="settle-method" disabled={disabled || !accountId}
        value={value} onChange={(event) => change(event.target.value)}>
        <option value="">Não informada</option>
        {value && !options?.some((method) => method.id === value) && <option value={value}>Forma selecionada indisponível</option>}
        {options?.map((method) => <option value={method.id} key={method.id}>{method.name}</option>)}
      </select>
      {methods.error && <p role="alert">Não foi possível consultar as formas de pagamento.</p>}
    </div>
  );
}
