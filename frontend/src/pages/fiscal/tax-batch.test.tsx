import { api, ApiError, rawRequest } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { TaxBatch } from './tax-batch';

vi.mock('@/api/client', async importOriginal => ({
  ...await importOriginal<typeof import('@/api/client')>(),
  rawRequest: vi.fn(),
}));
const host = document.createElement('div');
let root: Root;
const a = { id: 'a', name: 'Café', sku: 'A1' };
const b = { id: 'b', name: 'Pão', sku: 'B2' };
const dates = { from: '2026-12-31', to: '2027-01-01', destination: 'SP', recipient: 'consumer' };
const button = (name: string) => Array.from(host.querySelectorAll('button')).find(el => el.textContent === name)!;
const controls = () => host.querySelectorAll<HTMLInputElement>('input[type=checkbox]');
const field = (key: string) => host.querySelector<HTMLInputElement>('[name="' + key + '"]')!;
async function mount() {
  document.body.append(host);
  root = createRoot(host);
  vi.spyOn(api, 'page').mockResolvedValueOnce({ rows: [a], total: 11 }).mockResolvedValue({ rows: [b], total: 11 });
  const post = vi.spyOn(api, 'post').mockResolvedValue({
    revision: 'stamp',
    report: { ...dates, covered: 1, before: 1, after: 2, delta: 1, impacts: [
      { tax: 'pis', retained: 1, added: 0, removed: 0, before: 1, after: 1, contribution: 0 },
      { tax: 'cbs', retained: 0, added: 1, removed: 0, before: 0, after: 1, contribution: 1 },
      { tax: 'ipi', retained: 0, added: 0, removed: 1, before: 0, after: 0, contribution: 0 },
    ], rows: [
      { ...a, price: 10, quantity: 1, before: { amount: 1, version: 1, components: { pis: 1, ipi: 0 } }, after: { amount: 2, version: 2, components: { pis: 1, cbs: 1 } }, delta: 1 },
      { ...b, price: 10, quantity: 1, issue: 'both', delta: null },
    ] },
  });
  root.render(<QueryClientProvider client={new QueryClient()}><TaxBatch base="/store" scope="company/store" /></QueryClientProvider>);
  await vi.waitFor(() => expect(host.textContent).toContain('Café'));
  field('from').value = dates.from;
  field('to').value = dates.to;
  field('destination').value = dates.destination;
  return post;
}
afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
});
it('keeps the selection across pages and filters uncovered products', async () => {
  const post = await mount();
  controls()[1].click();
  button('Próxima').click();
  await vi.waitFor(() => expect(host.textContent).toContain('Pão'));
  controls()[1].click();
  await vi.waitFor(() => expect(host.textContent).toContain('2 selecionados'));
  button('Simular lote').click();
  await vi.waitFor(() => expect(host.textContent).toContain('1 de 2 produtos comparáveis'));
  expect(post).toHaveBeenCalledWith('/store/tax/batch', {
    ...dates, allProducts: false, items: [{ productId: 'a', quantity: 1 }, { productId: 'b', quantity: 1 }],
  });
  controls()[2].click();
  await vi.waitFor(() => expect(host.querySelectorAll('tbody tr')).toHaveLength(1));
  expect(host.querySelector('tbody')!.textContent).toContain('Sem regra nas duas datas');
  button('Remover').click();
  await vi.waitFor(() => expect(host.querySelector('table')).toBeNull());
});
it('validates dates and checks the reviewed revision for a full export', async () => {
  const post = await mount();
  controls()[0].click();
  await vi.waitFor(() => expect(host.querySelector('[name=query]')).toBeNull());
  field('to').value = dates.from;
  button('Simular lote').click();
  await vi.waitFor(() => expect(host.textContent).toContain('posterior'));
  expect(post).not.toHaveBeenCalled();
  field('to').value = dates.to;
  button('Simular lote').click();
  await vi.waitFor(() => expect(button('PDF do lote completo')).toBeTruthy());
  vi.mocked(rawRequest).mockRejectedValueOnce(new ApiError(409, { status: 409, code: 'batch_changed' }));
  button('PDF do lote completo').click();
  await vi.waitFor(() => expect(host.textContent).toContain('O resultado mudou'));
  expect(rawRequest).toHaveBeenCalledWith('/store/tax/batch', {
    method: 'POST', body: { ...dates, allProducts: true, items: [] }, query: { format: 'pdf', revision: 'stamp' },
  });
});

it('distinguishes a removed zero amount from an absent component', async () => {
  await mount();
  controls()[0].click();
  await vi.waitFor(() => expect(host.querySelector('[name=query]')).toBeNull());
  button('Simular lote').click();
  await vi.waitFor(() => expect(button('IPI')).toBeTruthy());
  button('IPI').click();
  await vi.waitFor(() => expect(host.textContent).toContain('Produtos com IPI · 1'));
  const cells = () => Array.from(host.querySelector('caption')!.closest('table')!.querySelectorAll('tbody td'), el => el.textContent);
  expect(cells()[0]).toContain('0,00');
  expect(cells().slice(1)).toEqual(['Ausente', 'Removido']);
  button('CBS').click();
  await vi.waitFor(() => expect(cells()[2]).toBe('Incluído'));
  expect(cells()[0]).toBe('Ausente');
  expect(cells()[1]).toContain('1,00');
});
