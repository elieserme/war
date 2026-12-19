import { api, ApiError } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { TaxRules } from './tax-rules';
import { period, type Rule } from './tax-rule-view';

const issuer = { state: 'SP', regime: 'mei' };
const policy = {
  scenario: { ...issuer, operation: 'sale', classification: '19059090', origin: 0, cest: null,
    municipality: null, recipient: 'consumer', destination: 'SP' },
  reference: 'Teste interno', validFrom: '2026-01-01', validUntil: null, cfop: '5102',
  components: [{ tax: 'cbs', rate: 1, reduction: 0, code: '000', taxClass: '000001', includeFreight: true, includeOther: false }],
};
const first = { id: 'one', version: 1, policy };
const second = { id: 'two', version: 2, policy: { ...policy, validFrom: '2027-01-01' } };
const host = document.createElement('div');
let root: Root;
const control = (key: string) => host.querySelector<HTMLInputElement>('[name="' + key + '"]')!;
const button = (name: string) => Array.from(host.querySelectorAll('button')).find(b => b.textContent === name);
async function mount(rules: Rule[], manage = true) {
  vi.spyOn(api, 'get').mockResolvedValue(rules);
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <TaxRules base="/store" scope="company/store" issuer={issuer} manage={manage} />
    </QueryClientProvider>,
  );
  await vi.waitFor(() => expect(host.textContent).toContain(rules.length ? 'Teste interno' : 'Nenhuma regra publicada'));
}
afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
});

it('groups versions, closes the open predecessor and hides actions for readers', async () => {
  await mount([first, second], false);
  expect(host.querySelectorAll('article')).toHaveLength(1);
  expect(host.querySelectorAll('details')).toHaveLength(2);
  expect(period(policy, '2027-01-01', second.policy.validFrom)).toContain('Encerrada');
  expect(period(second.policy, '2027-01-01')).toContain('Vigente');
  expect(button('Novo cenário')).toBeUndefined();
  expect(button('Nova versão')).toBeUndefined();
});

it('reviews the latest scenario before publishing and handles a concurrent update', async () => {
  const post = vi.spyOn(api, 'post').mockRejectedValue(new ApiError(409, { status: 409, code: 'stale_tax_rule' }));
  await mount([first, second]);
  button('Nova versão')!.click();
  await vi.waitFor(() => expect(control('validFrom')).toBeTruthy());
  expect(control('classification')).toBeNull();
  control('validFrom').value = '2026-06-01';
  button('Revisar regra')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('respeitar o fim'));
  control('validFrom').value = '2028-01-01';
  control('cbs-rate').value = '1,123456';
  button('Revisar regra')!.click();
  await vi.waitFor(() => expect(button('Confirmar publicação')).toBeTruthy());
  expect(post).not.toHaveBeenCalled();
  button('Confirmar publicação')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('Já existe outra versão'));
  expect(post).toHaveBeenCalledWith('/store/tax/rules?expectedVersion=2', {
    ...policy, validFrom: '2028-01-01', components: [{ ...policy.components[0], rate: 1.123456 }],
  });
});

it('publishes a new service rule without sale parameters', async () => {
  const post = vi.spyOn(api, 'post').mockResolvedValue(first);
  await mount([]);
  button('Novo cenário')!.click();
  await vi.waitFor(() => expect(control('operation')).toBeTruthy());
  control('operation').value = 'service';
  control('operation').dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(control('iss')).toBeTruthy());
  expect(control('icms')).toBeNull();
  control('iss').click();
  control('classification').value = '0101';
  control('municipality').value = '3550308';
  control('reference').value = 'Serviço de teste';
  control('validFrom').value = '2027-01-01';
  control('iss-code').value = 'A';
  control('iss-rate').value = '2,5';
  await vi.waitFor(() => expect(control('iss-code').matches(':disabled')).toBe(false));
  button('Revisar regra')!.click();
  await vi.waitFor(() => expect(button('Confirmar publicação')).toBeTruthy());
  button('Confirmar publicação')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('Versão 1 publicada'));
  expect(post).toHaveBeenCalledWith('/store/tax/rules?expectedVersion=0', expect.objectContaining({
    scenario: { ...policy.scenario, operation: 'service', origin: null, classification: '0101', municipality: '3550308' },
    cfop: null, components: [expect.objectContaining({ tax: 'iss', rate: 2.5, includeFreight: false })],
  }));
});
