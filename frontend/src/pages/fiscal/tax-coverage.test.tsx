import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { TaxCoverage } from './tax-coverage';

const host = document.createElement('div');
let root: Root;
const field = (name: string) => host.querySelector<HTMLInputElement>('[name="' + name + '"]')!;
const submit = () => host.querySelector<HTMLButtonElement>('button[type=submit]')!.click();

async function mount() {
  document.body.append(host);
  root = createRoot(host);
  root.render(<QueryClientProvider client={new QueryClient()}>
    <TaxCoverage scope="company/user/store" base="/store" />
  </QueryClientProvider>);
  await vi.waitFor(() => expect(field('from')).toBeTruthy());
  field('from').value = '2027-01-01';
  field('to').value = '2027-03-31';
  field('destination').value = 'SP';
}
afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
});

it('keeps the overall percentage when filtering the list and displays the first gap', async () => {
  const get = vi.spyOn(api, 'get').mockResolvedValue({
    total: 4, covered: 3, percent: 75, matched: 1, more: false, counts: { covered: 3, gap: 1 },
    items: [{ id: 'p', sku: 'P1', name: 'Teste', status: 'gap', origin: 0, ncm: '19059090',
      missingFrom: '2027-02-01', missingThrough: '2027-02-28', nextStart: '2027-03-01' }],
  });
  await mount();
  field('status').value = 'pending';
  field('q').value = ' P1 ';
  submit();
  await vi.waitFor(() => expect(host.textContent).toContain('75%'));
  expect(get).toHaveBeenCalledWith('/store/tax/coverage', {
    from: '2027-01-01', to: '2027-03-31', destination: 'SP', recipient: 'consumer', q: 'P1', status: 'pending', page: 0,
  });
  expect(host.textContent).toContain('01/02/2027 a 28/02/2027');
  expect(host.textContent).toContain('Próximo início em 01/03/2027');
  field('destination').value = 'MG';
  field('destination').dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(host.querySelector('table')).toBeNull());
});

it('rejects long periods and shows an empty catalog without a percentage', async () => {
  const get = vi.spyOn(api, 'get').mockResolvedValue({ total: 0, items: [], counts: {} });
  await mount();
  field('to').value = '2028-01-02';
  submit();
  await vi.waitFor(() => expect(host.textContent).toContain('366 dias'));
  expect(get).not.toHaveBeenCalled();
  field('to').value = '2027-01-01';
  submit();
  await vi.waitFor(() => expect(host.textContent).toContain('Nenhum produto ativo'));
  expect(host.textContent).not.toContain('%');
});
