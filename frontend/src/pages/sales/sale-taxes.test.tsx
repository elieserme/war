import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { SaleTaxes } from './sale-taxes';

vi.mock('@/auth/auth-context', () => ({
  useAuth: () => ({ company: { id: 'company' }, user: { id: 'user' } }),
}));
const base = '/fiscal/establishments/store';
const path = base + '/tax/sales/sale';
const host = document.createElement('div');
let root: Root;
async function mount(completed = true) {
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <SaleTaxes saleId="sale" storeId="store" completed={completed} />
    </QueryClientProvider>,
  );
  await vi.waitFor(() => expect(host.querySelector('button')).toBeTruthy());
  expect(api.get).not.toHaveBeenCalled();
  host.querySelector('button')!.click();
  await vi.waitFor(() => expect(api.get).toHaveBeenCalledWith(path));
}
afterEach(() => {
  root.unmount();
  host.remove();
});
it('shows the issue for each sold item and resets the preview on edits', async () => {
  vi.spyOn(api, 'get').mockResolvedValue([]);
  const post = vi
    .spyOn(api, 'post')
    .mockResolvedValue({
      saleId: 'sale',
      issueDate: '2026-12-01',
      excluded: 1,
      items: [
        {
          id: 'line',
          product: { name: 'Pão', sku: 'P' },
          problem: { code: 'tax_rule_missing' },
        },
      ],
    });
  await mount();
  const form = host.querySelector('form')!;
  const uf = form.querySelector<HTMLSelectElement>('[name=destination]')!;
  uf.value = 'SP';
  form.querySelector<HTMLSelectElement>('[name=recipient]')!.value = 'consumer';
  form.requestSubmit();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Nenhuma regra vigente'),
  );
  expect(host.textContent).toContain('outra categoria');
  expect(post).toHaveBeenCalledExactlyOnceWith(path + '/preview', {
    operation: 'sale',
    recipient: 'consumer',
    destination: 'SP',
    municipality: null,
  });
  uf.value = 'RJ';
  uf.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() =>
    expect(host.textContent).not.toContain('Nenhuma regra vigente'),
  );
});
it('clears the previous result when reopening with an empty form', async () => {
  vi.spyOn(api, 'get').mockResolvedValue([]);
  vi.spyOn(api, 'post').mockResolvedValue({
    saleId: 'sale',
    issueDate: '2026-12-01',
    items: [],
  });
  await mount();
  const form = host.querySelector('form')!;
  form.querySelector<HTMLSelectElement>('[name=destination]')!.value = 'SP';
  form.querySelector<HTMLSelectElement>('[name=recipient]')!.value = 'consumer';
  form.requestSubmit();
  await vi.waitFor(() => expect(host.textContent).toContain('2026-12-01'));
  const toggle = host.querySelector('button')!;
  toggle.click();
  await vi.waitFor(() => expect(host.querySelector('form')).toBeNull());
  toggle.click();
  await vi.waitFor(() => expect(host.querySelector('form')).toBeTruthy());
  expect(host.textContent).not.toContain('2026-12-01');
});
it('shows the sold description from the document without recalculation', async () => {
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce([
      { id: 'doc', model: '65', status: 'cancelled', createdAt: '2026-01-01' },
    ])
    .mockResolvedValue({
      snapshot: {
        saleId: 'sale',
        items: [
          {
            id: 'a',
            product: { name: 'PAO FRANCES', sku: 'P' },
            tax: {
              item: { name: 'PAO FRANCES BÁSICO' },
              input: {
                amounts: {
                  quantity: 1,
                  unitPrice: 10,
                  discount: 0,
                  freight: 0,
                },
              },
              rule: { version: 1, policy: { scenario: {}, components: [] } },
              components: [],
            },
          },
        ],
      },
    });
  const post = vi.spyOn(api, 'post');
  await mount(false);
  expect(host.querySelector('form')).toBeNull();
  await vi.waitFor(() => expect(host.querySelector('select')).toBeTruthy());
  const doc = host.querySelector('select')!;
  doc.value = 'doc';
  doc.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(host.textContent).toContain('PAO FRANCES'));
  expect(host.textContent).not.toContain('BÁSICO');
  expect(post).not.toHaveBeenCalled();
});
