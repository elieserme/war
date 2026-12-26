import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router';
import { afterEach, expect, it, vi } from 'vitest';
import { PurchaseImportPage } from './purchase-import-page';

vi.mock('@/layouts/app/components/page-header', () => ({ PageToolbar: () => null }));

const host = document.createElement('div');
let root: Root;

afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
});

it('keeps the source form open without XML and links an existing receipt', async () => {
  const key = '35261011444777000161550010000000011000000019';
  const post = vi.spyOn(api, 'post')
    .mockResolvedValueOnce({ key, xmlAvailable: false, receipt: null })
    .mockResolvedValueOnce({ key, xmlAvailable: false, receipt: { id: 'receipt', code: 'REC-1' } });
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <MemoryRouter>
      <QueryClientProvider client={new QueryClient()}>
        <PurchaseImportPage />
      </QueryClientProvider>
    </MemoryRouter>,
  );
  await vi.waitFor(() => expect(host.querySelectorAll('[role="tab"]')).toHaveLength(2));
  const tab = host.querySelectorAll<HTMLButtonElement>('[role="tab"]')[1];
  tab.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));
  tab.click();
  await vi.waitFor(() => expect(host.querySelector('#nfe-key')).toBeTruthy());
  const input = host.querySelector<HTMLInputElement>('#nfe-key')!;
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(input, key);
  input.dispatchEvent(new Event('input', { bubbles: true }));
  const search = () => Array.from(host.querySelectorAll('button')).find(button => button.textContent?.includes('Buscar'))!;
  await vi.waitFor(() => expect(search().disabled).toBe(false));
  search().click();
  await vi.waitFor(() => expect(host.textContent).toContain('selecione o arquivo'));
  expect(post).toHaveBeenCalledWith('/purchase-receipts/nfe-by-key', { key });
  search().click();
  await vi.waitFor(() => expect(host.querySelector('a')?.getAttribute('href')).toBe('/purchasing/receipts/receipt'));
  expect(host.textContent).toContain('REC-1');
  expect(host.textContent).not.toContain('Criar recebimento');
});
