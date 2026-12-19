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
