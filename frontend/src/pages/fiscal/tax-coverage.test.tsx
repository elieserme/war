import { api, ApiError } from '@/api/client';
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

it('reviews changes across pages and preserves each original CEST before one submission', async () => {
  const first = { ...item, cest: '1234567' };
  const second = { ...item, id: 'p2', sku: 'P2', version: 52, origin: 1 };
  const get = vi.spyOn(api, 'get').mockResolvedValueOnce({ ...data, items: [first], more: true })
    .mockResolvedValueOnce({ ...data, items: [second] })
    .mockResolvedValue({ ...data, items: [], matched: 0, covered: 2, total: 2, percent: 100 });
  const post = vi.spyOn(api, 'post').mockResolvedValue({ updated: 2, unchanged: 0 });
  await mount(true);
  submit();
  await vi.waitFor(() => expect(button('Selecionar página')).toBeTruthy());
  button('Selecionar página')!.click();
  button('Próxima')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('P2'));
  host.querySelector<HTMLInputElement>('[aria-label="Selecionar P2"]')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('2 de 100 selecionados'));
  button('Corrigir em lote')!.click();
  await vi.waitFor(() => expect(field('ncm')).toBeTruthy());
  field('ncm').value = '01020304';
  button('Aplicar à tabela')!.click();
  await vi.waitFor(() => expect(host.querySelector<HTMLInputElement>('[aria-label="ncm P2"]')!.value).toBe('01020304'));
  button('Revisar lote')!.click();
  await vi.waitFor(() => expect(button('Confirmar lote')).toBeTruthy());
  expect(host.textContent).toContain('Alterações em 2 de 2 produtos');
  expect(post).not.toHaveBeenCalled();
  button('Confirmar lote')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('Lote concluído'));
  expect(post).toHaveBeenCalledTimes(1);
  expect(post).toHaveBeenCalledWith('/store/tax/coverage/classifications', [
    { productId: 'p1', classification: { productVersion: 45, ncm: '01020304', cest: '1234567', origin: 0 } },
    { productId: 'p2', classification: { productVersion: 52, ncm: '01020304', cest: null, origin: 1 } },
  ]);
  await vi.waitFor(() => expect(host.textContent).toContain('100%'));
  expect(get).toHaveBeenLastCalledWith('/store/tax/coverage', expect.objectContaining({ page: 0 }));
});

it('requires an explicit CEST removal and blocks repeated confirmation after a conflict', async () => {
  const issue = { code: 'stale_product', status: 409, productIds: ['p1'] };
  vi.spyOn(api, 'get').mockResolvedValue({ ...data, items: [{ ...item, ncm: '19059090', cest: '1234567' }] });
  const post = vi.spyOn(api, 'post').mockRejectedValue(new ApiError(409, issue));
  await mount(true);
  submit();
  await vi.waitFor(() => expect(button('Selecionar página')).toBeTruthy());
  button('Selecionar página')!.click();
  await vi.waitFor(() => expect(button('Corrigir em lote')!.disabled).toBe(false));
  button('Corrigir em lote')!.click();
  await vi.waitFor(() => expect(field('cestMode')).toBeTruthy());
  button('Revisar lote')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('Nenhum produto foi alterado'));
  field('cestMode').value = 'remove';
  field('cestMode').dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(field('cestMode').value).toBe('remove'));
  button('Aplicar à tabela')!.click();
  await vi.waitFor(() => expect(host.querySelector<HTMLInputElement>('[aria-label="cest P1"]')!.value).toBe(''));
  button('Revisar lote')!.click();
  await vi.waitFor(() => expect(button('Confirmar lote')).toBeTruthy());
  button('Confirmar lote')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('produtos modificados. P1'));
  expect(button('Confirmar lote')!.disabled).toBe(true);
  expect(post).toHaveBeenCalledWith('/store/tax/coverage/classifications', [
    { productId: 'p1', classification: { productVersion: 45, ncm: '19059090', cest: null, origin: 0 } },
  ]);
});

it('does not show batch controls without product update permission', async () => {
  vi.spyOn(api, 'get').mockResolvedValue(data);
  await mount(false, true);
  submit();
  await vi.waitFor(() => expect(host.querySelector('tbody')).toBeTruthy());
  expect(button('Corrigir em lote')).toBeUndefined();
  expect(host.querySelector('input[type=checkbox]')).toBeNull();
});

it('blocks invalid spreadsheets and waits for confirmation after preview', async () => {
  const classification = { ncm: '01012100', cest: null, origin: 0, productVersion: 8 };
  const post = vi.spyOn(api, 'post')
    .mockResolvedValueOnce({ errors: [{ line: 3, code: 'duplicate' }], changes: [], unchanged: 0 })
    .mockResolvedValueOnce({ errors: [], changes: [{
      id: 'abc', sku: 'A', name: 'Teste', version: 8, origin: 0, cest: '1234567', classification,
    }], unchanged: 0 })
    .mockResolvedValueOnce({ updated: 1, unchanged: 0 });
  await mount(true);
  const input = host.querySelector<HTMLInputElement>('input[type=file]')!;
  const file = new File(['test'], 'teste.xlsx');
  Object.defineProperty(input, 'files', { value: [file] });
  const upload = () => input.dispatchEvent(new Event('change', { bubbles: true }));
  const action = (name: string) => Array.from(host.querySelectorAll('button')).find(b => b.textContent === name);
  upload();
  await vi.waitFor(() => expect(host.textContent).toContain('Linha 3'));
  expect(action('Revisar planilha')).toBeUndefined();
  upload();
  await vi.waitFor(() => expect(action('Revisar planilha')).toBeTruthy());
  action('Revisar planilha')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('01012100'));
  expect(post).toHaveBeenCalledTimes(2);
  action('Confirmar lote')!.click();
  await vi.waitFor(() => expect(post).toHaveBeenLastCalledWith('/store/tax/coverage/classifications',
    [{ productId: 'abc', classification }]));
});

it('loads references on demand and saves an NCM with source and revision', async () => {
  const catalog = { revision: 0, enforce: false, entries: [] };
  const get = vi.spyOn(api, 'get').mockResolvedValue(catalog);
  const entry = { ncm: '01012100', cest: null, description: 'Teste', source: 'Fixture', from: '2020-01-01', until: null };
  const post = vi.spyOn(api, 'post').mockResolvedValue({ ...catalog, revision: 1, entries: [entry] });
  await mount(true, true);
  button('Referências NCM e CEST')!.click();
  await vi.waitFor(() => expect(button('Nova referência')).toBeTruthy());
  expect(get).toHaveBeenCalledWith('/store/tax/references');
  button('Nova referência')!.click();
  await vi.waitFor(() => expect(field('refNcm')).toBeTruthy());
  field('refNcm').value = entry.ncm;
  field('description').value = entry.description;
  field('source').value = entry.source;
  field('refFrom').value = entry.from;
  button('Salvar referência')!.click();
  await vi.waitFor(() => expect(post).toHaveBeenCalledWith('/store/tax/references', { ...catalog, entries: [entry] }));
  await vi.waitFor(() => expect(host.textContent).toContain('Revisão 1'));
  expect(button('Ativar validação')?.disabled).toBe(false);
});

it('allows read-only reference lookup without management actions', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({ revision: 2, enforce: true, entries: [] });
  await mount();
  button('Referências NCM e CEST')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('Revisão 2'));
  expect(button('Nova referência')).toBeUndefined();
  expect(button('Desativar validação')).toBeUndefined();
});

it('requires confirmation before publishing a Siscomex preview', async () => {
  const current = { revision: 3, enforce: false, entries: [] };
  const entry = { ncm: '01012100', cest: null, description: 'Teste', source: 'Fixture', from: '2020-01-01', until: null };
  const catalog = { ...current, entries: [entry] };
  vi.spyOn(api, 'get').mockResolvedValue(current);
  const post = vi.spyOn(api, 'post')
    .mockResolvedValueOnce({ catalog, added: [entry], changed: [], missing: [], productCount: 0, products: [] })
    .mockResolvedValueOnce({ ...catalog, revision: 4 });
  await mount(true, true);
  button('Referências NCM e CEST')!.click();
  await vi.waitFor(() => expect(button('Consultar NCM no Siscomex')).toBeTruthy());
  button('Consultar NCM no Siscomex')!.click();
  await vi.waitFor(() => expect(button('Confirmar atualização')).toBeTruthy());
  expect(post).toHaveBeenCalledTimes(1);
  expect(post).toHaveBeenCalledWith('/store/tax/references/preview?kind=siscomex', undefined);
  button('Confirmar atualização')!.click();
  await vi.waitFor(() => expect(post).toHaveBeenLastCalledWith('/store/tax/references', catalog));
  await vi.waitFor(() => expect(host.textContent).toContain('Revisão 4'));
});

it('shows the last scan separately from a newer reference revision', async () => {
  vi.spyOn(api, 'get').mockResolvedValueOnce({ revision: 2, enforce: false, entries: [] }).mockResolvedValue([
    { kind: 'saved', at: '2026-12-19T13:00:00Z', revision: 2 },
    { kind: 'checked', at: '2026-12-19T12:00:00Z', revision: 1, added: 0, changed: 1,
      missing: 1, expiringCest: 0, productCount: 1, skus: ['SKU-REF'] },
  ]);
  await mount();
  button('Referências NCM e CEST')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('SKU-REF'));
  expect(host.textContent).toContain('O cadastro mudou');
  expect(host.textContent).toContain('Confirme as ausências');
});

it('filters the whole catalog from the compliance panel and shows reference impact', async () => {
  const get = vi.spyOn(api, 'get').mockResolvedValue({
    total: 3, covered: 2, percent: 66.67, matched: 1, more: false, counts: { covered: 2, gap: 1 },
    compliance: { enforce: true, severity: { regular: 1, attention: 0, critical: 2 },
      referenceExpired: 1, referenceIssues: 1, evolution: [{ at: '2026-12-19T10:00:00Z', productCount: 2, revision: 1 }] },
    items: [{ id: 'id', name: 'Produto', sku: 'ABC', status: 'covered', reference: 'ncm_expired', origin: 0 }],
  });
  await mount(true);
  field('q').value = 'ABC';
  submit();
  await vi.waitFor(() => expect(host.textContent).toContain('NCM vencido'));
  expect(host.textContent).toContain('19/12/2026');
  button('Referências vencidas · 1')!.click();
  await vi.waitFor(() => expect(get).toHaveBeenLastCalledWith('/store/tax/coverage',
    expect.objectContaining({ status: 'reference_expired', q: undefined, page: 0 })));
  expect(field('q').value).toBe('');
  expect(field('status').value).toBe('reference_expired');
  expect(button('Selecionar página')).toBeTruthy();
});

it('compares daily regular percentages and displays the resolved products', async () => {
  const point = { state: 'SP', regime: 'mei', enforce: true, total: 2, attention: 0, openedSkus: [], resolvedSkus: [] };
  vi.spyOn(api, 'get').mockResolvedValue([
    { ...point, day: '2026-12-19', regular: 1, critical: 1, percent: 50, opened: null, resolved: null },
    { ...point, day: '2026-12-20', regular: 2, critical: 0, percent: 100, opened: 0, resolved: 1, resolvedSkus: ['MON1'] },
  ]);
  await mount();
  button('Histórico de conformidade')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('+50 p.p.'));
  expect(host.textContent).toContain('MON1');
  expect(button('Exportar histórico (.xlsx)')?.disabled).toBe(false);
});
