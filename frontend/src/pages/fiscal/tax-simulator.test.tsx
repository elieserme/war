import { api, ApiError } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { TaxSimulator } from './tax-simulator';

const host = document.createElement('div');
let root: Root;
const component = { tax: 'ibs_city', amount: 0.25, rate: 1, basis: 25, deduction: 0, code: '000', taxClass: '000001' };
const rule = {
  version: 1,
  policy: {
    validFrom: '2026-01-01', reference: 'Regra interna',
    scenario: { regime: 'mei', state: 'SP', classification: '19059090' },
    components: [{ tax: 'ibs_city', reduction: 0, includeFreight: true }],
  },
};
const input = { competence: '2026-12-31' };
const control = (name: string) => host.querySelector<HTMLInputElement>('[name="' + name + '"]')!;
function submit(index: number) {
  host.querySelectorAll('form')[index].dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}
async function mount(kind = 'product', canSave = false) {
  const get = vi.spyOn(api, 'get').mockResolvedValue([{ id: 'p1', name: 'Teste', sku: 'A1', kind, salePrice: '12.5000' }]);
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <TaxSimulator base="/store" canSave={canSave} />
    </QueryClientProvider>,
  );
  await vi.waitFor(() => expect(control('q')).toBeTruthy());
  control('q').value = ' A1 ';
  submit(0);
  await vi.waitFor(() => expect(host.querySelector('select')).toBeTruthy());
  expect(get).toHaveBeenCalledWith('/products', { q: 'A1', active: true, size: 21 });
  const select = host.querySelector('select')!;
  select.value = 'p1';
  select.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(control('competence')).toBeTruthy());
  control('competence').value = input.competence;
  control('destination').value = 'SP';
}
afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
});

it('compares dates, parses local decimals and clears stale results', async () => {
  const post = vi.spyOn(api, 'post').mockResolvedValue({
    input, compareTo: '2027-01-01', beforeRule: rule, afterRule: { ...rule, version: 2 },
    changes: [{ tax: 'ibs_city', before: null, after: component, status: 'added', amountDelta: null, basisDelta: null }],
  });
  await mount();
  control('compareTo').value = '2027-01-01';
  control('quantity').value = '2';
  control('freight').value = '2,10';
  control('discount').value = '2,10';
  submit(1);
  await vi.waitFor(() => expect(host.textContent).toContain('IBS municipal'));
  expect(post).toHaveBeenCalledWith('/store/tax/compare?compareTo=2027-01-01', expect.objectContaining({
    productId: 'p1', operation: 'sale', competence: input.competence,
    amounts: { quantity: 2, unitPrice: 12.5, freight: 2.1, discount: 2.1, other: 0 },
  }));
  expect(host.textContent).toContain('Ausente na regra');
  expect(host.textContent).toContain('Versão 2');
  expect(host.textContent).not.toContain('Valor R$');
  control('destination').value = 'MG';
  control('destination').dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(host.querySelector('table')).toBeNull());
});

it('simulates a service without freight or other expenses', async () => {
  const post = vi.spyOn(api, 'post').mockResolvedValue({ input, rule, components: [component] });
  await mount('service');
  expect(control('freight')).toBeNull();
  control('municipality').value = '3550308';
  submit(1);
  await vi.waitFor(() => expect(host.textContent).toContain('Resultado por tributo'));
  expect(post).toHaveBeenCalledWith('/store/tax/simulate', expect.objectContaining({
    operation: 'service', municipality: '3550308', amounts: expect.objectContaining({ freight: 0, other: 0 }),
  }));
});

it('blocks invalid dates and decimals and identifies a missing second rule', async () => {
  const problem = { code: 'tax_rule_missing', field: 'compareTo', status: 422 };
  const post = vi.spyOn(api, 'post').mockRejectedValue(new ApiError(422, problem));
  await mount();
  control('compareTo').value = input.competence;
  submit(1);
  await vi.waitFor(() => expect(host.textContent).toContain('posterior'));
  control('compareTo').value = '2027-01-01';
  control('discount').value = '1,555';
  submit(1);
  await vi.waitFor(() => expect(host.textContent).toContain('casas decimais'));
  expect(post).not.toHaveBeenCalled();
  control('discount').value = '0';
  submit(1);
  await vi.waitFor(() => expect(host.textContent).toContain('Não há regra vigente para a segunda'));
});

it('reuses the operation id after losing a save response', async () => {
  const post = vi.spyOn(api, 'post').mockRejectedValueOnce(new Error('offline'))
    .mockResolvedValue({ input, rule, components: [component] });
  await mount('product', true);
  const save = host.querySelector<HTMLButtonElement>('button[value=save]')!;
  save.click();
  await vi.waitFor(() => expect(host.querySelector('[role=alert]')).toBeTruthy());
  save.click();
  await vi.waitFor(() => expect(host.textContent).toContain('Cálculo gravado'));
  expect(post.mock.calls[0][0]).toBe('/store/tax/calculations');
  expect(post.mock.calls[0]).toEqual(post.mock.calls[1]);
  expect(save.disabled).toBe(true);
});
