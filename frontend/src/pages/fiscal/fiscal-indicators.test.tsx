import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { FiscalIndicators } from './fiscal-indicators';

const host = document.createElement('div');
let root: Root;
function mount() {
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <FiscalIndicators base="/store" scope="company/store" allSales={false} />
    </QueryClientProvider>,
  );
}
afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
});

it('changes the daily measure without adding overlapping categories', async () => {
  const get = vi.spyOn(api, 'get').mockResolvedValue({
    asOf: '2026-12-18T12:00:00Z',
    series: [
      { day: '2026-12-17', total: 3, authorized: 1, rejected: 1, review: 1, overdue: 1 },
      { day: '2026-12-18', total: 1, authorized: 1, rejected: 0, review: 0, overdue: 0 },
    ],
  });
  mount();
  await vi.waitFor(() => expect(host.textContent).toContain('Documentos 4'));
  expect(host.textContent).toContain('Somente suas vendas');
  host.querySelectorAll<HTMLButtonElement>('button[aria-pressed]')[2].click();
  await vi.waitFor(() => expect(host.textContent).toContain('Rejeitados por dia'));
  expect(Array.from(host.querySelectorAll('figure strong'), el => el.textContent)).toEqual(['1', '0']);
  expect(get).toHaveBeenCalledTimes(1);
});

it('filters by model and shows the empty period', async () => {
  const get = vi.spyOn(api, 'get').mockResolvedValue({ series: [] });
  mount();
  await vi.waitFor(() => expect(host.textContent).toContain('Nenhum documento'));
  const select = host.querySelector('select')!;
  select.value = 'nfse';
  select.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(get).toHaveBeenCalledWith('/store/indicators', expect.objectContaining({ model: 'nfse' })));
});
