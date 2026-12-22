import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vitest';
import { api } from '@/api/client';
import { SettleDialog } from './settle-dialog';

vi.mock('@/auth/auth-context', () => ({ useAuth: () => ({ can: () => true }) }));
vi.mock('@/api/sales', async (original) => ({
  ...(await original<typeof import('@/api/sales')>()),
  usePaymentMethods: () => ({ data: [
    {id: 'pix', name: 'Pix', active: true, financialAccountId: 'bank'},
    {id: 'other', name: 'Outra', active: true, financialAccountId: 'other'},
  ] }),
}));

vi.mock('@/api/finance', async (original) => ({
  ...(await original<typeof import('@/api/finance')>()),
  useAccounts: () => ({ data: [{ id: 'other', storeId: 'other-store', kind: 'checking', name: 'Outra loja' }, { id: 'bank', kind: 'checking', name: 'Banco' }] }),
}));

it('replays the exact settlement after a lost response', async () => {
  const post = vi.spyOn(api, 'post').mockRejectedValueOnce(new Error('Network')).mockResolvedValueOnce({});
  const close = vi.fn();
  const host = document.createElement('div');
  document.body.appendChild(host);
  const root = createRoot(host);
  const button = (label: string) => [...document.querySelectorAll('button')].find((b) => b.textContent?.includes(label));
  try {
    root.render(
      <QueryClientProvider client={new QueryClient()}>
        <SettleDialog target={{ id: 'part', kind: 'receivable', label: 'Venda', remaining: '25.00', dueDate: '2025-02-10' }} onOpenChange={close} />
      </QueryClientProvider>,
    );
    await vi.waitFor(() => expect(button('Receber')?.disabled).toBe(false));
    const method = document.querySelector<HTMLSelectElement>('#settle-method')!;
    expect([...method.options].map(option => option.value)).toEqual(['', 'pix']);
    method.value = 'pix';
    method.dispatchEvent(new Event('change', { bubbles: true }));
    await vi.waitFor(() => expect(method.value).toBe('pix'));
    button('Receber')!.click();
    await vi.waitFor(() => expect(button('Repetir baixa')).toBeTruthy());
    expect(document.querySelector<HTMLInputElement>('#settle-amount')!.matches(':disabled')).toBe(true);
    button('Repetir baixa')!.click();
    await vi.waitFor(() => expect(close).toHaveBeenCalledWith(false));
    expect(post.mock.calls[0]).toEqual(['/financial-installments/part/settle', expect.objectContaining({
      id: expect.stringMatching(/^[0-9a-f-]{14}7/), accountId: 'bank', paymentMethodId: 'pix', amount: '25.00', expectedRemaining: '25.00',
    })]);
    expect(post.mock.calls[1]).toEqual(post.mock.calls[0]);
  } finally {
    root.unmount();
    host.remove();
    post.mockRestore();
  }
});
