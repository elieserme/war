import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { FiscalMonitor } from './fiscal-monitor';

const host = document.createElement('div');
let root: Root;
const dispatch = vi.fn();
const base = '/fiscal/establishments/store';
const row = {
  id: 'doc',
  model: '55',
  saleId: 'sale',
  stage: 'issue',
  state: 'review',
  code: 'exchange_failed',
  createdAt: '2026-12-18T12:00:00Z',
  dispatched: true,
};
const first = {
  items: [row],
  totals: { all: 73, review: 2, mail_failed: 1 },
  next: 'cursor',
};
function mount(manage = true) {
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <FiscalMonitor
        base={base}
        scope="scope"
        manage={manage}
        dispatch={dispatch}
      />
    </QueryClientProvider>,
  );
}
const button = (s: string) =>
  Array.from(host.querySelectorAll('button')).find((x) =>
    x.textContent?.startsWith(s),
  );
afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
  dispatch.mockClear();
});
it('shows totals beyond the current page and resets the cursor on filter changes', async () => {
  const get = vi
    .spyOn(api, 'get')
    .mockResolvedValueOnce(first)
    .mockResolvedValueOnce({ ...first, items: [], next: null })
    .mockResolvedValue(first);
  mount();
  await vi.waitFor(() => expect(button('Todos')?.textContent).toContain('73'));
  expect(host.textContent).toContain('Falha de comunicação');
  button('Próxima página')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('Página 2'));
  expect(get).toHaveBeenCalledWith(
    base + '/monitor',
    expect.objectContaining({ before: 'cursor' }),
  );
  button('Em revisão')!.click();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Em revisão · Página 1'),
  );
  expect(get).toHaveBeenLastCalledWith(base + '/monitor', {
    model: undefined,
    filter: 'review',
    before: undefined,
  });
  const select = host.querySelector('select')!;
  select.value = '65';
  select.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() =>
    expect(get).toHaveBeenLastCalledWith(base + '/monitor', {
      model: '65',
      filter: 'review',
      before: undefined,
    }),
  );
});
it('opens dispatch details without showing mail controls to a non-manager', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    ...first,
    items: [{ ...row, mail: 'failed' }],
  });
  mount(false);
  await vi.waitFor(() => expect(button('Detalhes')).toBeTruthy());
  expect(button('Falha de e-mail')).toBeUndefined();
  expect(host.textContent).not.toContain('E-mail ·');
  button('Detalhes')!.click();
  await vi.waitFor(() => expect(button('Consultar transmissão')).toBeTruthy());
  button('Consultar transmissão')!.click();
  expect(dispatch).toHaveBeenLastCalledWith('doc');
});
it('opens service invoice history without exposing the send form', async () => {
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce({
      ...first,
      items: [
        {
          ...row,
          model: 'nfse',
          state: 'authorized',
          dispatched: false,
          mail: 'failed',
        },
      ],
    })
    .mockResolvedValueOnce({
      id: 'doc',
      status: 'nfse_authorized',
      environment: 'restricted',
      enabled: true,
      mailEnabled: true,
      hasMail: true,
      key: 'abc',
      attempts: 1,
    })
    .mockResolvedValue([
      {
        id: 'job',
        key: 'abc',
        status: 'failed',
        attempts: 6,
        createdAt: row.createdAt,
      },
    ]);
  mount();
  await vi.waitFor(() => expect(button('Detalhes')).toBeTruthy());
  button('Detalhes')!.click();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Tentativas esgotadas'),
  );
  expect(button('Solicitar novo envio')).toBeUndefined();
  expect(button('Baixar DANFSe em PDF')).toBeTruthy();
});
