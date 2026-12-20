import { api, ApiError } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vitest';
import { AnnualSeatHistory } from './annual-seat-history';

it('pages through receipts and clears the visible invoice when access is revoked', async () => {
  const row = {
    operationId: 'op',
    invoiceId: 'bill-id',
    activationDate: '2024-12-31',
    cycleStart: '2024-01-01',
    renewalDate: '2025-01-01',
    annualUnitPrice: '366.00',
    total: '1.00',
    remainingDays: 1,
    cycleDays: 366,
    quantity: 1,
    status: 'open',
    paidAt: null,
  };
  const get = vi
    .spyOn(api, 'get')
    .mockResolvedValueOnce({
      items: [{ ...row, pendingRefundAmount: '0.55' }],
      next: 'op',
    })
    .mockResolvedValueOnce({
      items: [
        {
          ...row,
          operationId: 'old',
          invoiceId: null,
          total: '0.00',
          status: 'no_charge',
        },
      ],
      next: null,
    })
    .mockResolvedValueOnce({
      items: [{ ...row, status: 'paid', paidAt: '2025-01-01T01:00:00Z' }],
      next: 'op',
    })
    .mockResolvedValueOnce({
      items: [
        {
          ...row,
          status: 'partially_refunded',
          refundedAmount: '0.75',
          paidAt: '2025-01-01T01:00:00Z',
        },
      ],
      next: null,
    })
    .mockResolvedValueOnce({
      items: [
        {
          ...row,
          status: 'refunded',
          paidAt: '2025-01-01T01:00:00Z',
          refundedAt: '2025-01-02T01:00:00Z',
        },
      ],
      next: null,
    })
    .mockRejectedValue(new ApiError(403, { status: 403, code: 'forbidden' }));
  const host = document.createElement('div');
  const root = createRoot(host);
  const click = (label: string) =>
    Array.from(host.querySelectorAll('button'))
      .find((b) => b.textContent === label)!
      .click();
  try {
    root.render(
      <QueryClientProvider client={new QueryClient()}>
        <AnnualSeatHistory scope="payer" />
      </QueryClientProvider>,
    );
    await vi.waitFor(() => expect(host.textContent).toContain('Em aberto'));
    expect(host.textContent).toContain('Reembolso em revisão');
    expect(host.textContent).toContain('0,55');
    expect(host.textContent).toContain('1 de 366 dias');
    click('Próxima');
    await vi.waitFor(() => expect(host.textContent).toContain('Sem cobrança'));
    expect(get).toHaveBeenLastCalledWith(
      '/billing/annual-seats/history',
      { after: 'op' },
      expect.anything(),
    );
    expect(host.textContent).not.toContain('bill-id');
    click('Anterior');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Pagamento aprovado em 31/12/2024'),
    );
    expect(host.textContent).toContain('bill-id');
    expect(host.textContent).not.toContain('Reembolso em revisão');
    click('Atualizar');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Reembolso parcial'),
    );
    expect(host.textContent).toContain('0,75');
    expect(host.textContent).toContain('mantém as vagas');
    click('Atualizar');
    await vi.waitFor(() => expect(host.textContent).toContain('Reembolsada'));
    expect(host.textContent).toContain(
      'Reembolso integral registrado em 01/01/2025',
    );
    expect(host.textContent).toContain('Pagamento aprovado em 31/12/2024');
    click('Atualizar');
    await vi.waitFor(() => expect(host.textContent).toBe(''));
  } finally {
    root.unmount();
    get.mockRestore();
  }
});
