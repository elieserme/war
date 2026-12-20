import { api, ApiError } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vitest';
import { RefundReviews } from './refund-reviews';

it('keeps payer reviews read only and hides them after access is lost', async () => {
  const get = vi
    .spyOn(api, 'get')
    .mockResolvedValueOnce([
      {
        invoiceId: 'pending-bill',
        reviewReference: 'tenant/payer/pending-bill',
        pendingRefundAmount: '12.45',
        lastReceivedAt: '2026-01-01T01:00:00Z',
      },
    ])
    .mockRejectedValue(new ApiError(403, { status: 403, code: 'forbidden' }));
  const host = document.createElement('div');
  const root = createRoot(host);
  try {
    root.render(
      <QueryClientProvider client={new QueryClient()}>
        <RefundReviews scope="payer" />
      </QueryClientProvider>,
    );
    await vi.waitFor(() => expect(host.textContent).toContain('pending-bill'));
    expect(host.textContent).toContain('12,45');
    expect(host.textContent).toContain('tenant/payer/pending-bill');
    expect(host.textContent).toContain('31/12/2025');
    expect(host.querySelectorAll('button')).toHaveLength(1);
    expect(host.querySelector('button')?.textContent).toBe(
      'Atualizar pendências',
    );
    host.querySelector('button')!.click();
    await vi.waitFor(() => expect(host.textContent).toBe(''));
  } finally {
    root.unmount();
    get.mockRestore();
  }
});
