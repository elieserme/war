import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot } from 'react-dom/client';
import { MemoryRouter } from 'react-router';
import { expect, it, vi } from 'vitest';
import { CompanyGroup } from './company-group';

vi.mock('@/auth/auth-context', () => ({
  useAuth: () => ({
    user: { id: 'owner' },
    reload: vi.fn(),
    switchCompany: vi.fn(),
  }),
}));

it('submits the unmasked CNPJ and keeps the current company selected', async () => {
  const host = document.createElement('div');
  document.body.appendChild(host);
  const root = createRoot(host);
  const client = new QueryClient();
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  const get = vi.spyOn(api, 'get').mockResolvedValue({
    canCreate: true,
    companies: [
      { id: '1', tradeName: 'Matriz', legalName: 'Matriz', billing: true },
    ],
  });
  try {
    root.render(
      <MemoryRouter>
        <QueryClientProvider client={client}>
          <CompanyGroup id="1" dirty={false} />
        </QueryClientProvider>
      </MemoryRouter>,
    );
    await vi.waitFor(() => expect(host.textContent).toContain('Nova empresa'));
    host.querySelector('button')!.click();
    await vi.waitFor(() =>
      expect(document.getElementById('new-company-cnpj')).toBeTruthy(),
    );
    const cnpj = document.getElementById(
      'new-company-cnpj',
    ) as HTMLInputElement;
    Object.getOwnPropertyDescriptor(
      HTMLInputElement.prototype,
      'value',
    )!.set!.call(cnpj, '11.222.333/0001-81');
    cnpj.dispatchEvent(new Event('input', { bubbles: true }));
    const form = cnpj.form!;
    form.querySelector<HTMLInputElement>('[name="legalName"]')!.value =
      'Nova Ltda';
    form.querySelector<HTMLInputElement>('[name="tradeName"]')!.value = 'Nova';
    await vi.waitFor(() => expect(cnpj.value).toBe('11.222.333/0001-81'));
    form.requestSubmit();
    await vi.waitFor(() =>
      expect(post).toHaveBeenCalledWith('/companies', {
        cnpj: '11222333000181',
        legalName: 'Nova Ltda',
        tradeName: 'Nova',
        taxRegime: 'simples_nacional',
      }),
    );
    expect(host.textContent).toContain('Matriz');
    expect(get).toHaveBeenCalledWith('/companies');
  } finally {
    root.unmount();
    client.clear();
    host.remove();
    vi.restoreAllMocks();
  }
});
