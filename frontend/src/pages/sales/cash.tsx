/**
 * The cash session of the operator in the store (02 §7.3): the current one
 * (GET /cash-sessions/current, 404 = none) and the dialog that opens it. The page of the
 * sessions (supply, withdrawal, close) is in the finance phase.
 */
import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { LoaderCircle } from '@/components/icons';
import { toast } from 'sonner';
import { api, ApiError, errorMessage } from '@/api/client';
import type { CashSession, FinancialAccount } from '@/api/sales';
import { useAuth } from '@/auth/auth-context';
import { parseDecimal } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { FormAlert } from '@/components/erp/form-alert';

export function useCurrentCash(storeId: string | null) {
  const { company } = useAuth();
  return useQuery({
    queryKey: ['cash-sessions', company?.id, 'current', storeId],
    queryFn: async ({ signal }) => {
      try {
        return await api.get<CashSession>('/cash-sessions/current', { storeId }, { signal });
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) return null;
        throw error;
      }
    },
    enabled: !!company && !!storeId,
  });
}

export function OpenCashDialog({ open, onOpenChange, storeId, onOpened }: { open: boolean; onOpenChange: (open: boolean) => void; storeId: string; onOpened?: (session: CashSession) => void }) {
  const { company } = useAuth();
  const queryClient = useQueryClient();
  const [accountId, setAccountId] = useState('');
  const [amount, setAmount] = useState('');
  const accounts = useQuery({
    queryKey: ['financial-accounts', company?.id, 'cash'],
    queryFn: ({ signal }) => api.get<FinancialAccount[]>('/financial-accounts', { kind: 'cash', active: 'true', size: 50, sort: 'name' }, { signal }),
    enabled: open,
  });
  // The cash account of the store, else the first one
  const options = (accounts.data ?? []).filter((account) => !account.storeId || account.storeId === storeId);
  useEffect(() => {
    if (!accountId && options.length) setAccountId((options.find((account) => account.storeId === storeId) ?? options[0]).id);
  }, [options, accountId, storeId]);

  const mutation = useMutation({
    mutationFn: () =>
      api.post<CashSession>('/cash-sessions/open', { storeId, financialAccountId: accountId, openingAmount: parseDecimal(amount) ?? '0' }),
    onSuccess: (session) => {
      toast.success('Caixa aberto.');
      queryClient.invalidateQueries({ queryKey: ['cash-sessions'] });
      onOpenChange(false);
      setAmount('');
      onOpened?.(session);
    },
  });

  return (
    <Dialog open={open} onOpenChange={(value) => !mutation.isPending && onOpenChange(value)}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Abrir caixa</DialogTitle>
          <DialogDescription>O dinheiro das vendas entra neste caixa até ele ser fechado.</DialogDescription>
        </DialogHeader>
        <form
          className="grid gap-4"
          onSubmit={(event) => {
            event.preventDefault();
            mutation.mutate();
          }}
        >
          <div className="space-y-4">
            <div className="space-y-2">
              <Label>Conta do caixa</Label>
              <Select value={accountId} onValueChange={setAccountId}>
                <SelectTrigger aria-label="Conta do caixa" className="w-full">
                  <SelectValue placeholder={accounts.isLoading ? 'Carregando…' : 'Nenhuma conta do tipo caixa'} />
                </SelectTrigger>
                <SelectContent>
                  {options.map((account) => (
                    <SelectItem key={account.id} value={account.id}>
                      {account.name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-2">
              <Label htmlFor="opening-amount">Troco inicial (R$)</Label>
              <Input id="opening-amount" inputMode="decimal" placeholder="0,00" value={amount} onChange={(event) => setAmount(event.target.value)} autoFocus />
            </div>
            {mutation.error && <FormAlert message={errorMessage(mutation.error)} />}
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)} disabled={mutation.isPending}>
              Agora não
            </Button>
            <Button type="submit" disabled={!accountId || mutation.isPending}>
              {mutation.isPending && <LoaderCircle className="animate-spin" />}
              Abrir caixa
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
