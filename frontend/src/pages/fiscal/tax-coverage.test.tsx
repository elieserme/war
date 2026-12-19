import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { TaxCoverage } from './tax-coverage';

const host = document.createElement('div');
let root: Root;
const field = (name: string) => host.querySelector<HTMLInputElement>('[name="' + name + '"]')!;
const submit = () => host.querySelector<HTMLButtonElement>('button[type=submit]')!.click();

async function mount(update = false, manage = false) {
  document.body.append(host);
  root = createRoot(host);
  root.render(<QueryClientProvider client={new QueryClient()}>
    <TaxCoverage update={update} manage={manage} scope="company/user/store" base="/store" />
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

const button = (label: string) => Array.from(host.querySelectorAll('button')).find(b => b.textContent === label);
const item = { id: 'p1', sku: 'P1', name: 'Produto', origin: 0, version: 45, status: 'ncm' };
const data = { issuer: { regime: 'mei', state: 'SP' }, total: 1, matched: 1, covered: 0, percent: 0,
  counts: { ncm: 1 }, items: [item], rules: [] };

it('reviews a narrow classification update and refreshes coverage automatically', async () => {
  const get = vi.spyOn(api, 'get').mockResolvedValueOnce(data).mockResolvedValue({
    ...data, covered: 1, percent: 100, counts: { covered: 1 }, items: [{ ...item, status: 'covered', ncm: '19059090' }],
  });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  await mount(true);
  submit();
  await vi.waitFor(() => expect(button('Corrigir classificação')).toBeTruthy());
  button('Corrigir classificação')!.click();
  await vi.waitFor(() => expect(field('ncm')).toBeTruthy());
  field('ncm').value = '19059090';
  button('Revisar classificação')!.click();
  await vi.waitFor(() => expect(button('Confirmar alteração')).toBeTruthy());
  expect(post).not.toHaveBeenCalled();
  button('Confirmar alteração')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('100%'));
  expect(get).toHaveBeenCalledTimes(2);
  expect(post).toHaveBeenCalledWith('/store/tax/coverage/p1/classification',
    { productVersion: 45, ncm: '19059090', cest: null, origin: 0 });
});

it('prepares the precise sale scenario without granting product edits', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({ ...data, items: [{ ...item, status: 'missing', ncm: '19059090',
    missingFrom: '2027-01-01' }] });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  await mount(false, true);
  submit();
  await vi.waitFor(() => expect(button('Criar regra')).toBeTruthy());
  expect(button('Corrigir classificação')).toBeUndefined();
  button('Criar regra')!.click();
  await vi.waitFor(() => expect(field('validFrom')).toBeTruthy());
  expect(field('validFrom').value).toBe('2027-01-01');
  expect(field('classification')).toBeNull();
  expect(host.textContent).toContain('NCM 19059090');
  field('cfop').value = '5102';
  field('reference').value = 'Teste';
  field('pis').click();
  await vi.waitFor(() => expect(field('pis-code').matches(':disabled')).toBe(false));
  field('pis-code').value = '99';
  field('pis-rate').value = '1';
  field('pis-other').value = 'false';
  button('Revisar regra')!.click();
  await vi.waitFor(() => expect(button('Confirmar publicação')).toBeTruthy());
  button('Confirmar publicação')!.click();
  await vi.waitFor(() => expect(post).toHaveBeenCalledWith('/store/tax/coverage/p1/rules', {
    expectedVersion: 0, productVersion: 45, policy: expect.objectContaining({
      scenario: { regime: 'mei', state: 'SP', operation: 'sale', destination: 'SP', recipient: 'consumer',
        classification: '19059090', origin: 0, cest: null, municipality: null },
    }),
  }));
});
