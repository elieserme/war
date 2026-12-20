import { api, ApiError } from '@/api/client';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vitest';
import { AnnualSeats } from './annual-seats';

const quote = {
  quantity: 1,
  annualUnitPrice: '366.00',
  cycleStart: '2024-01-01',
  renewalDate: '2025-01-01',
  activationDate: '2024-12-31',
  remainingDays: 1,
  cycleDays: 366,
  total: '1.00',
};

function screen() {
  const host = document.createElement('div');
  const root = createRoot(host);
  root.render(
    <AnnualSeats storageKey="annual-test" initial={quote} payer="Matriz" />,
  );
  const click = (label: string) =>
    Array.from(host.querySelectorAll('button'))
      .find((button) => button.textContent === label)!
      .click();
  return { root, host, click };
}

it('reviews the exact quote before invoicing and retries the same operation', async () => {
  const post = vi
    .spyOn(api, 'post')
    .mockRejectedValueOnce(new TypeError('lost'))
    .mockResolvedValue({ ...quote, invoiceId: 'invoice-id' });
  const { root, host, click } = screen();
  try {
    await vi.waitFor(() => expect(host.textContent).toContain('1 de 366'));
    expect(host.textContent).toContain('01/01/2025');
    expect(host.textContent).toContain('nova confirmação na empresa pagadora');
    click('Revisar contratação');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Confirmar contratação'),
    );
    expect(post).not.toHaveBeenCalled();
    click('Confirmar contratação');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Reenviar confirmação'),
    );
    expect(post).toHaveBeenCalledWith('/billing/annual-seats', {
      operationId: expect.any(String),
      quantity: 1,
      activationDate: '2024-12-31',
      renewalDate: '2025-01-01',
      annualUnitPrice: '366.00',
      expectedTotal: '1.00',
    });
    root.render(
      <AnnualSeats
        key="reload"
        storageKey="annual-test"
        initial={{ ...quote, total: '9.00' }}
        payer="Matriz"
      />,
    );
    await vi.waitFor(() =>
      expect(host.textContent).not.toContain('Não foi possível confirmar'),
    );
    expect(post).toHaveBeenCalledTimes(1);
    click('Reenviar confirmação');
    await vi.waitFor(() => expect(host.textContent).toContain('invoice-id'));
    expect(post.mock.calls[0]).toEqual(post.mock.calls[1]);
    expect(sessionStorage.getItem('annual-test')).toBeNull();
    expect(host.querySelector('button')).toBeNull();
  } finally {
    root.unmount();
    vi.restoreAllMocks();
  }
});

it('requires a new preview after a stale quote', async () => {
  vi.spyOn(api, 'post').mockRejectedValue(
    new ApiError(409, { status: 409, code: 'seat_quote_changed' }),
  );
  const get = vi.spyOn(api, 'get').mockResolvedValue(quote);
  const { root, host, click } = screen();
  try {
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Revisar contratação'),
    );
    click('Revisar contratação');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Confirmar contratação'),
    );
    click('Confirmar contratação');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('A simulação mudou'),
    );
    expect(host.textContent).not.toContain('Confirmar contratação');
    click('Simular valor');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Revisar contratação'),
    );
    expect(get).toHaveBeenCalledWith('/billing/annual-seats/quote', {
      quantity: 1,
    });
  } finally {
    root.unmount();
    vi.restoreAllMocks();
  }
});
