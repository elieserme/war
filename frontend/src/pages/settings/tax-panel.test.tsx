import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { TaxPanel } from './tax-panel';
import { assessment, policy } from './tax-policy';

const access = vi.hoisted(() => ({ write: true }));
vi.mock('@/auth/auth-context', () => ({
  useAuth: () => ({
    can: (permission: string) => permission === 'products.read' || access.write,
  }),
}));
const issuer = { state: 'SP', regime: 'mei' };
const product = {
  id: 'p',
  kind: 'product',
  sku: '001',
  name: 'PAO FRANCES BÁSICO',
  origin: 0,
  ncm: '12345678',
};
const id = '01950234-5555-7777-8888-999999999999';
const base = '/fiscal/establishments/store';
function fields() {
  const d = new FormData();
  for (const [k, v] of Object.entries({
    start: '2026-01-01',
    destination: 'SP',
    recipient: 'consumer',
    cfop: '5000',
    icms: 'on',
    icmsCode: '001',
    icmsRate: '1.234567',
    icmsOther: 'on',
    reference: 'Teste',
    quantity: '2',
    unitPrice: '4.5',
    freight: '10',
  }))
    d.set(k, v);
  return d;
}
it('scopes goods by classification and keeps explicit expense flags', () => {
  const rule = policy(fields(), product, issuer);
  expect(rule.scenario).toMatchObject({
    classification: product.ncm,
    origin: 0,
    cest: null,
    operation: 'sale',
  });
  expect(rule.scenario).not.toHaveProperty('productId');
  expect(rule.components).toEqual([
    {
      tax: 'icms',
      rate: 1.234567,
      code: '001',
      includeOther: true,
      includeFreight: false,
      taxClass: null,
      reduction: 0,
    },
  ]);
});
it('excludes goods components and charges from service requests', () => {
  const service = { ...product, kind: 'service', serviceCode: '001' };
  const d = fields();
  d.set('municipality', '3550308');
  d.set('iss', 'on');
  d.set('issCode', 'A');
  const r = policy(d, service, issuer);
  expect(r.scenario).toMatchObject({
    origin: null,
    classification: '001',
    municipality: '3550308',
    operation: 'service',
  });
  expect(r.cfop).toBeNull();
  expect(r.components.map((c) => c.tax)).toEqual(['iss']);
  expect(assessment(d, service, id).amounts.freight).toBe(0);
});
it('rejects incompatible destinations, invalid periods and empty policies', () => {
  const d = fields();
  d.set('destination', 'RJ');
  expect(() => policy(d, product, issuer)).toThrow(/CFOP/);
  d.set('cfop', '6000');
  d.set('end', '2026-01-01');
  expect(() => policy(d, product, issuer)).toThrow(/vigência/);
  d.delete('icms');
  expect(() => policy(d, product, issuer)).toThrow(/tributo/);
});
const snapshot = {
  id,
  rule: { version: 1, policy: policy(fields(), product, issuer) },
  item: { name: 'PAO FRANCES' },
  variant: { sku: '001' },
  gross: 9,
  input: assessment(fields(), product, id),
  components: [],
};
let root: Root | undefined;
const host = document.createElement('div');
const button = (name: string) =>
  Array.from(host.querySelectorAll('button')).find(
    (b) => b.textContent === name,
  );
async function mount(write: boolean) {
  access.write = write;
  vi.spyOn(api, 'get').mockImplementation(async (path) =>
    path === '/products' ? [product] : path === '/variants' ? [] : snapshot,
  );
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <TaxPanel issuer={issuer} states={['SP']} scope="test" base={base} />
    </QueryClientProvider>,
  );
  await vi.waitFor(() => expect(button('Histórico')).toBeTruthy());
}
afterEach(() => {
  root?.unmount();
  root = undefined;
  host.remove();
});
it('retrieves the archived description without reading the current product', async () => {
  await mount(false);
  expect(button('Nova versão')).toBeUndefined();
  button('Histórico')!.click();
  await vi.waitFor(() => expect(button('Consultar')).toBeTruthy());
  host.querySelector<HTMLInputElement>('input[name=id]')!.value = id;
  button('Consultar')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('PAO FRANCES'));
  expect(host.textContent).not.toContain('BÁSICO');
  expect(api.get).toHaveBeenCalledExactlyOnceWith(
    base + '/tax/calculations/' + id,
  );
});
it('previews first and posts to the archive only on explicit request', async () => {
  await mount(true);
  const post = vi.spyOn(api, 'post').mockResolvedValue(snapshot);
  button('Simular')!.click();
  await vi.waitFor(() => expect(button('Buscar')).toBeTruthy());
  button('Buscar')!.click();
  await vi.waitFor(() =>
    expect(host.querySelector('option[value=p]')).toBeTruthy(),
  );
  const select = host.querySelector('select')!;
  select.value = 'p';
  select.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(button('Calcular e arquivar')).toBeTruthy());
  const form = button('Calcular e arquivar')!.form!;
  for (const [name, value] of Object.entries({
    unitPrice: '4.5',
    competence: '2026-01-01',
    recipient: 'consumer',
  }))
    (form.elements.namedItem(name) as HTMLInputElement).value = value;
  form.requestSubmit(form.querySelector('button')!);
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Prévia sem gravação'),
  );
  expect(post).toHaveBeenCalledExactlyOnceWith(
    base + '/tax/simulate',
    expect.objectContaining({
      productId: 'p',
      id: expect.stringMatching(/-7...-/),
    }),
  );
  button('Calcular e arquivar')!.click();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Simulação arquivada'),
  );
  expect(post).toHaveBeenLastCalledWith(
    base + '/tax/calculations',
    expect.objectContaining({ productId: 'p' }),
  );
});
