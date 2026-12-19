import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vitest';
import { TaxHistory } from './tax-history';

it('compares saved inputs across pages and filters archived records', async () => {
  const host = document.createElement('div');
  document.body.append(host);
  const root = createRoot(host);
  const rule = { version: 1, policy: { scenario: { state: 'SP', regime: 'mei', classification: '19059090' },
    components: [], validFrom: '2026-01-01' } };
  const input = { competence: '2026-02-01', recipient: 'consumer', amounts: { quantity: 1, unitPrice: 5, discount: 0, freight: 0 } };
  const entry = (id: string) => ({ createdAt: '2026-01-01T00:00:00Z', snapshot: {
    id, input, rule, components: [], gross: 5, item: { name: 'Item ' + id, sku: 'P1', unit: 'UN' }, variant: { sku: 'V1' },
  } });
  const get = vi.spyOn(api, 'get').mockResolvedValueOnce({ items: [entry('a')], more: true })
    .mockResolvedValueOnce({ items: [entry('b')], more: false })
    .mockResolvedValueOnce({ input, compareTo: input.competence, beforeRule: rule, afterRule: rule, changes: [] })
    .mockResolvedValue({ items: [], more: false });
  try {
    root.render(<QueryClientProvider client={new QueryClient()}><TaxHistory base="/store" scope="user/store" /></QueryClientProvider>);
    const button = (name: string) => Array.from(host.querySelectorAll('button')).find(b => b.textContent === name)!;
    const choose = () => host.querySelector<HTMLInputElement>('input[type=checkbox]')!.click();
    await vi.waitFor(() => expect(host.textContent).toContain('Item a'));
    choose();
    await vi.waitFor(() => expect(host.textContent).toContain('Primeiro cálculo'));
    button('Próxima').click();
    await vi.waitFor(() => expect(host.textContent).toContain('Item b'));
    choose();
    await vi.waitFor(() => expect(host.textContent).toContain('Comparação por tributo'));
    expect(get).toHaveBeenCalledWith('/store/tax/calculations/a/compare/b');
    button('Limpar seleção').click();
    host.querySelector<HTMLInputElement>('input[name=q]')!.value = ' P1 ';
    host.querySelector('select')!.value = 'pis';
    button('Filtrar').click();
    await vi.waitFor(() => expect(host.textContent).toContain('Nenhum cálculo'));
    expect(get).toHaveBeenLastCalledWith('/store/tax/calculations', expect.objectContaining({ page: 0, q: 'P1', tax: 'pis' }));
  } finally {
    root.unmount();
    host.remove();
    vi.restoreAllMocks();
  }
});
