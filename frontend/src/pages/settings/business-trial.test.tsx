import { api, ApiError } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vitest';
import { BusinessTrial } from './business-trial';

const essential = {
  usage: { activeUsers: 1, reservedSeats: 0, stores: 1 },
  plan: 'essencial',
  trialStatus: 'available',
  maxUsers: 2,
  maxStores: 1,
  trialDays: 14,
};
function render() {
  const host = document.createElement('div');
  const root = createRoot(host);
  const client = new QueryClient();
  root.render(
    <QueryClientProvider client={client}>
      <BusinessTrial scope="tenant" payer="Pagadora">
        Assinatura existente
      </BusinessTrial>
    </QueryClientProvider>,
  );
  const click = (label: string) =>
    Array.from(host.querySelectorAll('button'))
      .find((x) => x.textContent === label)!
      .click();
  return { root, host, client, click };
}
it('reviews payer and preserves the free days on monthly confirmation', async () => {
  const trialEndsAt = '2026-12-25T01:00:00Z';
  const plan = {
    ...essential,
    trialStatus: 'active',
    trialEndsAt,
    payerId: 'payer',
    monthlyPrice: '499.00',
    canSubscribe: true,
  };
  const get = vi
    .spyOn(api, 'get')
    .mockResolvedValueOnce(plan)
    .mockResolvedValue({
      ...plan,
      monthlyStartsAt: trialEndsAt,
      canSubscribe: false,
    });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  const { root, host, client, click } = render();
  try {
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Contratar Empresarial'),
    );
    Array.from(host.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Contratar Empresarial'))
      ?.click();
    await vi.waitFor(() => expect(host.textContent).toContain('Pagadora'));
    expect(host.textContent).toContain('avaliação permanece gratuita');
    expect(post).not.toHaveBeenCalled();
    click('Confirmar contratação mensal');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('avaliação gratuita continua'),
    );
    expect(post).toHaveBeenCalledWith('/billing/plan/monthly', {
      operationId: expect.any(String),
      expectedPrice: 499,
      companyId: 'payer',
      trialEndsAt,
    });
  } finally {
    root.unmount();
    client.clear();
    get.mockRestore();
    post.mockRestore();
  }
});
it('shows the last issued invoice and confirmed credit', async () => {
  const get = vi.spyOn(api, 'get').mockResolvedValue({
    ...essential,
    plan: 'empresarial',
    trialStatus: 'unavailable',
    monthlyStartsAt: '2026-12-25T01:00:00Z',
    monthlyPrice: '499.00',
    latestInvoice: {
      invoiceId: 'invoice-01',
      startsAt: '2026-12-25T01:00:00Z',
      endsAt: '2027-01-25T01:00:00Z',
      total: '499.00',
      paidAt: '2026-12-26T01:00:00Z',
      refunded: '12.00',
    },
  });
  const { root, host, client } = render();
  try {
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Fatura invoice-01'),
    );
    expect(host.textContent).toContain('Pagamento confirmado');
    expect(host.textContent).toContain('Reembolso confirmado');
    expect(host.textContent).not.toContain('Avaliar Empresarial');
  } finally {
    root.unmount();
    client.clear();
    get.mockRestore();
  }
});
it.each([true, false])(
  'reviews cancellation before stopping renewal, trial=%s',
  async (active) => {
    const monthlyStartsAt = '2026-12-25T01:00:00Z';
    const expectedEnd = active ? monthlyStartsAt : '2027-01-25T01:00:00Z';
    const cancellationOffer = {
      operationId: 'order',
      companyId: 'payer',
      expectedEnd,
    };
    const plan = {
      ...essential,
      plan: 'empresarial',
      trialStatus: active ? 'active' : 'unavailable',
      monthlyStartsAt,
      monthlyPrice: '499.00',
    };
    const get = vi
      .spyOn(api, 'get')
      .mockResolvedValueOnce({ ...plan, cancellationOffer })
      .mockResolvedValue({ ...plan, accessEndsAt: expectedEnd });
    const post = vi.spyOn(api, 'post').mockResolvedValue({});
    const { root, host, client, click } = render();
    try {
      const label = active ? 'Cancelar contratação' : 'Cancelar renovação';
      await vi.waitFor(() => expect(host.textContent).toContain(label));
      click(label);
      await vi.waitFor(() =>
        expect(host.textContent).toContain(
          active
            ? 'primeira fatura não será emitida'
            : 'ciclo atual continua devido',
        ),
      );
      click('Manter contratação');
      await vi.waitFor(() => expect(host.textContent).toContain(label));
      expect(post).not.toHaveBeenCalled();
      click(label);
      await vi.waitFor(() =>
        expect(host.textContent).toContain('Confirmar cancelamento'),
      );
      click('Confirmar cancelamento');
      await vi.waitFor(() =>
        expect(host.textContent).toContain(
          active ? 'Contratação cancelada' : 'Renovação cancelada',
        ),
      );
      expect(post).toHaveBeenCalledWith(
        '/billing/plan/monthly/cancel',
        cancellationOffer,
      );
      expect(host.textContent).not.toContain(label);
    } finally {
      root.unmount();
      client.clear();
      get.mockRestore();
      post.mockRestore();
    }
  },
);
it('reviews the original terms before undoing one cancellation', async () => {
  const expectedEnd = '2027-01-25T01:00:00Z';
  const restoreOffer = {
    operationId: 'order',
    companyId: 'payer',
    expectedEnd,
    revision: 2,
  };
  const plan = {
    ...essential,
    plan: 'empresarial',
    trialStatus: 'unavailable',
    monthlyStartsAt: '2026-12-25T01:00:00Z',
    monthlyPrice: '499.00',
  };
  const get = vi
    .spyOn(api, 'get')
    .mockResolvedValueOnce({ ...plan, restoreOffer, accessEndsAt: expectedEnd })
    .mockResolvedValue(plan);
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  const { root, host, client, click } = render();
  try {
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Desfazer cancelamento'),
    );
    click('Desfazer cancelamento');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('não gera outra fatura'),
    );
    expect(post).not.toHaveBeenCalled();
    click('Confirmar retomada');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Início da cobrança'),
    );
    expect(post).toHaveBeenCalledWith(
      '/billing/plan/monthly/restore',
      restoreOffer,
    );
  } finally {
    root.unmount();
    client.clear();
    get.mockRestore();
    post.mockRestore();
  }
});
it('requires a fresh order after access ends', async () => {
  const get = vi
    .spyOn(api, 'get')
    .mockResolvedValue({
      ...essential,
      trialStatus: 'unavailable',
      previousOperationId: 'previous',
      canSubscribe: true,
      payerId: 'payer',
      monthlyPrice: '499.00',
      accessEndsAt: '2026-12-25T01:00:00Z',
    });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  const { root, host, client, click } = render();
  try {
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Contratar Empresarial'),
    );
    expect(host.textContent).not.toContain('Desfazer cancelamento');
    Array.from(host.querySelectorAll('button'))
      .find((b) => b.textContent?.includes('Contratar Empresarial'))
      ?.click();
    await vi.waitFor(() =>
      expect(host.textContent).toContain('A cobrança começa na confirmação'),
    );
    expect(post).not.toHaveBeenCalled();
    click('Confirmar contratação mensal');
    await vi.waitFor(() =>
      expect(post).toHaveBeenCalledWith('/billing/plan/monthly', {
        previousOperationId: 'previous',
        operationId: expect.any(String),
        companyId: 'payer',
        expectedPrice: 499,
        trialEndsAt: null,
      }),
    );
  } finally {
    root.unmount();
    client.clear();
    get.mockRestore();
    post.mockRestore();
  }
});
it('requires confirmation and does not start or extend a trial on page load', async () => {
  const get = vi.spyOn(api, 'get').mockResolvedValue(essential);
  const post = vi.spyOn(api, 'post').mockResolvedValue({
    ...essential,
    plan: 'empresarial',
    maxUsers: 10,
    maxStores: null,
    trialStatus: 'active',
    trialEndsAt: '2026-12-25T01:00:00Z',
  });
  const { root, host, client, click } = render();
  try {
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Essencial gratuito'),
    );
    expect(host.textContent).toContain('2 usuários');
    expect(host.textContent).toContain('Vagas livres · 1');
    expect(host.textContent).toContain('Limite de lojas atingido');
    click('Avaliar Empresarial');
    await vi.waitFor(() => expect(host.textContent).toContain('Cancelar'));
    click('Cancelar');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Avaliar Empresarial'),
    );
    expect(post).not.toHaveBeenCalled();
    click('Avaliar Empresarial');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Confirmar início'),
    );
    click('Confirmar início da avaliação');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Empresarial em avaliação'),
    );
    expect(post).toHaveBeenCalledTimes(1);
    expect(post).toHaveBeenCalledWith('/billing/plan/trial', {});
    expect(host.textContent).toContain('24/12/2026');
    expect(host.textContent).toContain('Lojas ilimitadas');
    get.mockResolvedValue({
      ...essential,
      trialStatus: 'expired',
      usage: { activeUsers: 2, reservedSeats: 3, stores: 2 },
      trialEndsAt: '2026-12-25T01:00:00Z',
    });
    await client.invalidateQueries();
    await vi.waitFor(() =>
      expect(host.textContent).toContain('A avaliação terminou'),
    );
    expect(host.querySelector('button')).toBeNull();
    expect(host.textContent).toContain('Vagas ocupadas · 5 de 2');
    expect(host.textContent).toContain('Acima do limite de vagas');
    expect(host.textContent).toContain('Acima do limite de lojas');
  } finally {
    root.unmount();
    client.clear();
    post.mockRestore();
    get.mockRestore();
  }
});
it('keeps existing subscription controls when the essential contract is absent', async () => {
  const get = vi
    .spyOn(api, 'get')
    .mockRejectedValue(new ApiError(404, { status: 404, code: 'not_found' }));
  const { root, host, client } = render();
  try {
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Assinatura existente'),
    );
  } finally {
    root.unmount();
    client.clear();
    get.mockRestore();
  }
});
