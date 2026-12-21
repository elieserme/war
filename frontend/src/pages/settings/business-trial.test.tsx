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
      <BusinessTrial scope="tenant">Assinatura existente</BusinessTrial>
    </QueryClientProvider>,
  );
  const click = (label: string) =>
    Array.from(host.querySelectorAll('button'))
      .find((x) => x.textContent === label)!
      .click();
  return { root, host, client, click };
}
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
