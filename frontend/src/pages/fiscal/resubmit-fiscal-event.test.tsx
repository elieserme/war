import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { api } from '@/api/client';
import type { FiscalDocument, FiscalEvent } from '@/api/fiscal';
import { ConfirmProvider } from '@/components/erp/confirm-dialog';
import { FiscalDocumentDetail, FiscalSection } from './fiscal-document-card';
import { InutilizationsSheet } from './inutilizations-sheet';

const auth = vi.hoisted(() => ({ can: vi.fn(), company: { id: 'company' } }));
vi.mock('@/auth/auth-context', () => ({ useAuth: () => auth }));

const correction: FiscalEvent = {
  id: 'event', kind: 'correction', sequence: 3, documentId: 'invoice',
  status: 'pending', environment: 'homologacao', text: 'Correção de dados adicionais',
  protocol: null, messages: [], createdAt: '2026-12-25T12:00:00Z',
};
const range: FiscalEvent = {
  ...correction, id: 'range', kind: 'inutilization', series: 7, model: 'nfe', start: 12, end: 16,
};
const invoice: FiscalDocument = {
  id: 'invoice', kind: 'nfe', status: 'authorized', number: '2', series: '1', amount: '10.00',
  accessKey: null, authorizedAt: correction.createdAt, cancelReason: null, cancelledAt: null,
  consultUrl: null, contingency: false, createdAt: correction.createdAt, customerName: null,
  environment: 'homologacao', issuedAt: null, linkUrl: null, messages: [], qrCode: null,
  sourceCode: '1', sourceId: 'sale', sourceType: 'sales_order', verificationCode: null,
};

let root: Root;
const host = document.createElement('div');
const button = (label: string) => Array.from(document.querySelectorAll('button')).find(b => b.textContent?.trim() === label);

function mount(event: FiscalEvent, issue = true) {
  auth.can.mockImplementation((permission: string) => issue && permission === 'fiscal.issue');
  const response = (item: FiscalEvent) => event.kind === 'correction' ? { ...invoice, corrections: [item] } : [item];
  const get = vi.spyOn(api, 'get').mockResolvedValue(response(event));
  const post = vi.spyOn(api, 'post');
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ConfirmProvider>
        {event.kind === 'correction'
          ? <FiscalDocumentDetail document={invoice} onChange={vi.fn()} />
          : <InutilizationsSheet open onOpenChange={vi.fn()} />}
      </ConfirmProvider>
    </QueryClientProvider>,
  );
  return { get, post, response };
}

afterEach(() => {
  root.unmount();
  host.remove();
  vi.restoreAllMocks();
});

it.each([
  [correction, 'Reenviar correção', 'carta de correção nº 3'],
  [range, 'Reenviar inutilização', 'série 7, números 12 a 16'],
] as const)('confirms the reserved event before resubmission and reloads its list (%s)', async (event, label, detail) => {
  const { get, post, response } = mount(event);
  await vi.waitFor(() => expect(button(label)).toBeDefined());
  button(label)!.click();
  await vi.waitFor(() => expect(document.body.textContent).toContain(detail));
  expect(post).not.toHaveBeenCalled();
  const registered = { ...event, status: 'registered' as const };
  get.mockResolvedValue(response(registered));
  post.mockResolvedValue(registered);
  button('Confirmar reenvio')!.click();
  await vi.waitFor(() => expect(document.body.textContent).toContain('Registrada'));
  expect(post).toHaveBeenCalledExactlyOnceWith(`/fiscal-events/${event.id}/refresh`);
  expect(button(label)).toBeUndefined();
});

it.each([correction, range])('requires fiscal.issue to resubmit $kind', async (event) => {
  const { post } = mount(event, false);
  await vi.waitFor(() => expect(document.body.textContent).toContain('Processando'));
  expect(document.body.textContent).not.toContain('Reenviar');
  expect(post).not.toHaveBeenCalled();
});

it('checks for a lost response without automatically resending', async () => {
  const { get, post } = mount(correction);
  post.mockRejectedValue(new TypeError('Failed to fetch'));
  await vi.waitFor(() => expect(button('Reenviar correção')).toBeDefined());
  button('Reenviar correção')!.click();
  await vi.waitFor(() => expect(button('Confirmar reenvio')).toBeDefined());
  button('Confirmar reenvio')!.click();
  await vi.waitFor(() => expect(document.body.textContent).toContain('Sem conexão com o servidor'));
  expect(get).toHaveBeenCalledTimes(2);
  expect(post).toHaveBeenCalledExactlyOnceWith('/fiscal-events/event/refresh');
});

it('recovers the reserved correction after a lost creation response', async () => {
  const { get, post, response } = mount(correction);
  get.mockResolvedValueOnce({ ...invoice, corrections: [] });
  post.mockRejectedValueOnce(new TypeError('Failed to fetch'));
  await vi.waitFor(() => expect(button('Carta de correção')).toBeDefined());
  button('Carta de correção')!.click();
  await vi.waitFor(() => expect(button('Enviar correção')).toBeDefined());
  const input = document.querySelector('#fiscal-correction')!;
  Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value')!.set!.call(input, correction.text);
  input.dispatchEvent(new Event('input', { bubbles: true }));
  button('Enviar correção')!.click();
  await vi.waitFor(() => expect(button('Reenviar correção')).toBeDefined());
  expect(button('Enviar correção')).toBeUndefined();
  expect(post).toHaveBeenCalledExactlyOnceWith('/fiscal-documents/invoice/correction', { text: correction.text });
  button('Reenviar correção')!.click();
  await vi.waitFor(() => expect(button('Confirmar reenvio')).toBeDefined());
  const result = { ...correction, status: 'rejected' as const };
  post.mockResolvedValue(result);
  get.mockResolvedValue(response(result));
  button('Confirmar reenvio')!.click();
  await vi.waitFor(() => expect(document.body.textContent).toContain('Rejeitada'));
  expect(post).toHaveBeenNthCalledWith(2, '/fiscal-events/event/refresh');
  expect(button('Reenviar correção')).toBeUndefined();
});

it('recovers a pending invoice after a lost issue response without repeating the POST', async () => {
  auth.can.mockReturnValue(true);
  const post = vi.spyOn(api, 'post').mockRejectedValue(new Error('Resposta perdida'));
  vi.spyOn(api, 'get').mockImplementation(async (path) => {
    if (path === '/fiscal/settings') return { nfe: { enabled: true } };
    return post.mock.calls.length ? [{ ...invoice, status: 'pending', authorizedAt: null }] : [];
  });
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { mutations: { retry: 1, retryDelay: 0 } } })}>
      <ConfirmProvider>
        <FiscalSection source="sales_order" sourceId="sale" sourceStatus="completed" />
      </ConfirmProvider>
    </QueryClientProvider>,
  );
  await vi.waitFor(() => expect(button('Emitir NF-e')).toBeDefined());
  button('Emitir NF-e')!.click();
  await vi.waitFor(() => expect(button('Consultar agora')).toBeDefined());
  expect(button('Emitir NF-e')).toBeUndefined();
  expect(button('Emitir de novo')).toBeUndefined();
  expect(post).toHaveBeenCalledExactlyOnceWith('/sales-orders/sale/nfe');
});
