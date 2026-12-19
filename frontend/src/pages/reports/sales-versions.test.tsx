import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vitest';
import { SalesVersions } from './sales-versions';

vi.mock('@/auth/auth-context', () => ({
  useAuth: () => ({ company: { id: 'company' }, user: { id: 'owner' } }),
}));
it('opens a private definition and reuses the operation after a lost save response', async () => {
  const client = new QueryClient();
  const host = document.createElement('div');
  document.body.appendChild(host);
  const root = createRoot(host);
  const filters = {
    dateFrom: '2026-01-01',
    dateTo: '2026-02-28',
    storeId: 'shop',
    groupBy: 'month',
  };
  const version = {
    ...filters,
    reportId: 'report',
    revision: 3,
    name: 'Receita',
    columns: ['saleCount', 'netSales'],
    createdAt: '2026-01-01T03:00:00Z',
  };
  vi.spyOn(api, 'get').mockResolvedValue({ items: [version], hasMore: false });
  const post = vi
    .spyOn(api, 'post')
    .mockRejectedValueOnce(new TypeError('offline'))
    .mockResolvedValue({ ...version, revision: 4 });
  const apply = vi.fn();
  const click = (label: string) =>
    Array.from(host.querySelectorAll('button'))
      .find((button) => button.textContent === label)!
      .click();
  try {
    root.render(
      <QueryClientProvider client={client}>
        <SalesVersions
          query={{ ...filters, columns: 'saleCount,netSales' }}
          valid
          apply={apply}
        />
      </QueryClientProvider>,
    );
    await vi.waitFor(() => expect(host.textContent).toContain('Receita'));
    click('Abrir');
    expect(apply).toHaveBeenCalledWith(filters, version.columns);
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Salvar nova versão'),
    );
    click('Salvar nova versão');
    await vi.waitFor(() => expect(host.textContent).toContain('Sem conexão'));
    click('Salvar nova versão');
    await vi.waitFor(() =>
      expect(host.querySelector('summary')?.textContent).toContain('v4'),
    );
    expect(post.mock.calls[0][1]).toEqual(post.mock.calls[1][1]);
    expect(post.mock.calls[0][1]).toMatchObject({
      reportId: 'report',
      expectedRevision: 3,
      columns: version.columns,
    });
    click('Salvar cópia');
    await vi.waitFor(() => expect(post).toHaveBeenCalledTimes(3));
    expect(post.mock.calls[2][1]).toMatchObject({
      expectedRevision: 0,
      reportId: expect.not.stringMatching(/^report$/),
    });
  } finally {
    root.unmount();
    host.remove();
    client.clear();
    vi.restoreAllMocks();
  }
});

it('publishes only after confirmation and opens a received definition as a new copy', async () => {
  const client = new QueryClient();
  const host = document.createElement('div');
  const root = createRoot(host);
  const source = {
    name: 'Draft',
    reportId: 'mine',
    revision: 2,
    storeId: null,
    columns: ['netSales'],
    dateFrom: '2026-01-01',
    dateTo: '2026-01-31',
    groupBy: 'month',
    createdAt: '2026-01-01T03:00:00Z',
  };
  const shared = {
    name: 'Shared',
    id: 'shared',
    revision: 1,
    storeId: null,
    columns: ['saleCount'],
    dateFrom: '2026-01-01',
    dateTo: '2026-01-31',
    groupBy: 'day',
    tenantWide: true,
  };
  const mock = vi.spyOn(api, 'get');
  mock.mockImplementation(async (path) =>
    path.endsWith('/shares')
      ? { items: [shared], hasMore: false }
      : { items: [source], shares: [], tenantPublisher: true, hasMore: false },
  );
  const post = vi.spyOn(api, 'post').mockResolvedValue(undefined);
  const apply = vi.fn();
  const click = (label: string) =>
    Array.from(host.querySelectorAll('button'))
      .find((button) => button.textContent === label)!
      .click();
  try {
    root.render(
      <QueryClientProvider client={client}>
        <SalesVersions valid query={{ columns: 'netSales' }} apply={apply} />
      </QueryClientProvider>,
    );
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Usar como modelo'),
    );
    click('Compartilhar no tenant');
    await vi.waitFor(() =>
      expect(host.textContent).toContain('Confirmar compartilhamento'),
    );
    expect(post).not.toHaveBeenCalled();
    click('Confirmar compartilhamento');
    await vi.waitFor(() =>
      expect(post).toHaveBeenCalledWith(
        '/reports/sales-item-totals/shares',
        expect.objectContaining({
          reportId: 'mine',
          revision: 2,
          audience: 'tenant',
        }),
      ),
    );
    await vi.waitFor(() =>
      expect(host.textContent).not.toContain('Confirmar compartilhamento'),
    );
    click('Usar como modelo');
    await vi.waitFor(() =>
      expect(apply).toHaveBeenCalledWith(
        expect.objectContaining({ groupBy: 'day', storeId: '' }),
        ['saleCount'],
      ),
    );
    expect(host.textContent).toContain('Salvar relatório');
  } finally {
    root.unmount();
    client.clear();
    vi.restoreAllMocks();
  }
});
