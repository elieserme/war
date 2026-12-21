import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vitest';
import { BatchSettlement, batchTotal, compatible } from './batch-settlement';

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
  useAccounts: () => ({
    data: [
      { id: 'other', storeId: 'other-store', name: 'Outra loja' },
      { id: 'bank', name: 'Banco' },
    ],
  }),
}));

const part = {
  id: 'a',
  kind: 'payable' as const,
  label: 'Conta A',
  dueDate: '2026-05-01',
  remaining: '10.10',
};
const rows = [part, { ...part, id: 'b', label: 'Conta B', remaining: '20.20' }];

it('keeps batches homogeneous, distinct and limited to one hundred installments', () => {
  expect(batchTotal(rows)).toBe('30.30');
  expect(compatible([part], rows[1])).toBe(true);
  expect(compatible(rows, part)).toBe(false);
  for (const other of [
    { storeId: 'store' },
    { kind: 'receivable' as const },
    { remaining: '0.00' },
  ]) {
    expect(compatible([part], { ...rows[1], ...other })).toBe(false);
  }
  expect(
    compatible(
      Array.from({ length: 100 }, (_, i) => ({ ...part, id: String(i) })),
      part,
    ),
  ).toBe(false);
});

it('locks the selected account and retries the original batch after response loss', async () => {
  const post = vi
    .spyOn(api, 'post')
    .mockRejectedValueOnce(new Error('Network'))
    .mockResolvedValueOnce([]);
  const clear = vi.fn();
  const host = document.createElement('div');
  document.body.appendChild(host);
  const root = createRoot(host);
  const button = (label: string) =>
    [...document.querySelectorAll('button')].find((b) =>
      b.textContent?.includes(label),
    );
  try {
    root.render(
      <QueryClientProvider client={new QueryClient()}>
        <BatchSettlement rows={rows} clear={clear} close={vi.fn()} />
      </QueryClientProvider>,
    );
    await vi.waitFor(() => expect(button('30,30')?.disabled).toBe(true));
    const account =
      document.querySelector<HTMLSelectElement>('#batch-account')!;
    expect([...account.options].map((o) => o.value)).toEqual(['', 'bank']);
    account.value = 'bank';
    account.dispatchEvent(new Event('change', { bubbles: true }));
    await vi.waitFor(() => expect(button('30,30')?.disabled).toBe(false));
    const method = document.querySelector<HTMLSelectElement>('#settle-method')!;
    expect([...method.options].map(option => option.value)).toEqual(['', 'pix']);
    method.value = 'pix';
    method.dispatchEvent(new Event('change', { bubbles: true }));
    await vi.waitFor(() => expect(method.value).toBe('pix'));
    button('30,30')!.click();
    await vi.waitFor(() => expect(button('Repetir lote')).toBeTruthy());
    expect(account.disabled).toBe(true);
    button('Repetir lote')!.click();
    await vi.waitFor(() => expect(clear).toHaveBeenCalledOnce());
    expect(post.mock.calls[0]).toEqual([
      '/financial-installments/settle-batch',
      expect.objectContaining({
        accountId: 'bank', paymentMethodId: 'pix',
        id: expect.stringMatching(/^[0-9a-f-]{14}7/),
        items: rows.map((row) => ({
          installmentId: row.id,
          amount: row.remaining,
          expectedRemaining: row.remaining,
        })),
      }),
    ]);
    expect(post.mock.calls[1]).toEqual(post.mock.calls[0]);
  } finally {
    root.unmount();
    host.remove();
    post.mockRestore();
  }
});
