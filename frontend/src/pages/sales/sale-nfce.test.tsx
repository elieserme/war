import type { ReactNode } from 'react';
import * as clientApi from '@/api/client';
import { api, ApiError } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { NfceStatus, RequestNfce } from './sale-nfce';

const host = document.createElement('div');
let root: Root;
const base = '/fiscal/establishments/store';
const props = { base, scope: ['company', 'user', 'sale'], refresh: vi.fn() };
const dispatch = base + '/homologation/dispatches/doc';
const button = (label: string) =>
  Array.from(host.querySelectorAll('button')).find((b) =>
    b.textContent?.includes(label),
  );
function mount(ui: ReactNode) {
  document.body.append(host);
  root = createRoot(host);
  const client = new QueryClient();
  root.render(<QueryClientProvider client={client}>{ui}</QueryClientProvider>);
}
afterEach(() => {
  root.unmount();
  host.remove();
  props.refresh.mockClear();
});
it('reserves only on submit and reuses the request after a lost response', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    issuer: { state: 'SP', stateRegistration: 'test', municipality: '3550308' },
    certificate: { validUntil: '2099-01-01' },
    series: [
      { model: 65, environment: 'homologation', series: 1, id: 's' },
      {
        model: 65,
        environment: 'homologation',
        series: 2,
        id: 't',
        terminalId: 'terminal',
      },
    ],
  });
  const post = vi
    .spyOn(api, 'post')
    .mockRejectedValueOnce(new TypeError())
    .mockResolvedValue({ id: 'doc' });
  mount(
    <RequestNfce
      payments={[
        { kind: 'cash' },
        { kind: 'pix', id: 'pix' },
        { kind: 'debit_card', id: 'card' },
      ]}
      {...props}
      destination="SP"
      saleId="sale"
    />,
  );
  await vi.waitFor(() => expect(button('Preparar')).toBeTruthy());
  button('Preparar')!.click();
  await vi.waitFor(() => expect(host.querySelector('form')).toBeTruthy());
  expect(host.querySelector('option[value=t]')).toBeNull();
  expect(post).not.toHaveBeenCalled();
  const form = host.querySelector('form')!;
  form.querySelector('select')!.value = 's';
  for (const el of form.querySelectorAll('input'))
    el.value = el.name === 'zip' ? '01001000' : 'Teste';
  form.querySelector<HTMLInputElement>('[type=checkbox]')!.checked = true;
  form.requestSubmit();
  await vi.waitFor(() =>
    expect(host.querySelector('[role=alert]')).toBeTruthy(),
  );
  form.requestSubmit();
  await vi.waitFor(() => expect(props.refresh).toHaveBeenCalledWith('doc'));
  expect(post).toHaveBeenCalledTimes(2);
  expect(post.mock.calls[0]).toEqual(post.mock.calls[1]);
  expect(post).toHaveBeenCalledWith(
    base + '/simulation/documents',
    expect.objectContaining({
      saleId: 'sale',
      model: '65',
      seriesId: 's',
      nfe: expect.objectContaining({
        payments: [
          { paymentId: 'pix', pixType: 'static' },
          { paymentId: 'card', integration: 2 },
        ],
      }),
      id: expect.stringMatching(/-7...-/),
    }),
  );
});
it('signs without dispatching', async () => {
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  mount(<NfceStatus {...props} id="doc" status="requested" issue />);
  await vi.waitFor(() => expect(button('Assinar')).toBeTruthy());
  expect(post).not.toHaveBeenCalled();
  button('Assinar')!.click();
  await vi.waitFor(() =>
    expect(post).toHaveBeenCalledExactlyOnceWith(
      base + '/simulation/documents/doc/events',
      expect.objectContaining({ action: 'sign' }),
    ),
  );
});
it('dispatches only after confirmation and reads the external protocol', async () => {
  vi.spyOn(api, 'get')
    .mockRejectedValueOnce(new ApiError(404, { status: 404 }))
    .mockResolvedValue({ status: 'authorized', protocol: '123', attempts: 1 });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  mount(<NfceStatus {...props} id="doc" status="validated" issue />);
  await vi.waitFor(() => expect(button('Enviar')).toBeTruthy());
  expect(post).not.toHaveBeenCalled();
  button('Enviar')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('Protocolo 123'));
  expect(post).toHaveBeenCalledExactlyOnceWith(dispatch);
  expect(button('Enviar')).toBeUndefined();
});
it('keeps read-only access when the user cannot issue', async () => {
  vi.spyOn(api, 'get').mockRejectedValue(new ApiError(404, { status: 404 }));
  mount(<NfceStatus {...props} id="doc" status="validated" issue={false} />);
  await vi.waitFor(() => expect(api.get).toHaveBeenCalledWith(dispatch));
  expect(button('Enviar')).toBeUndefined();
});

vi.mock('qrcode', () => ({ default: { toDataURL: async () => 'qr-test' } }));
const authorized = {
  status: 'authorized',
  authorizer: 'SP65',
  protocol: '123',
  attempts: 1,
  accessKey: '456',
};
const signedXml =
  '<NFe><infNFe Id="NFe456"><ide><mod>65</mod><tpAmb>2</tpAmb></ide></infNFe><qrCode>teste</qrCode></NFe>';
const ready = {
  ...props,
  id: 'doc',
  saleId: 'sale',
  status: 'validated',
  issue: false,
};
it('opens the matching DANFE without granting cancellation to a reader', async () => {
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce(authorized)
    .mockResolvedValue({
      id: 'doc',
      saleId: 'sale',
      signedXml,
      protocol: '123',
    });
  mount(<NfceStatus {...ready} />);
  await vi.waitFor(() => expect(button('Visualizar DANFE')).toBeTruthy());
  expect(button('Cancelar NFC-e')).toBeUndefined();
  button('Visualizar DANFE')!.click();
  await vi.waitFor(() =>
    expect(document.querySelector('#nfce-preview')?.textContent).toContain(
      'SEM VALOR FISCAL',
    ),
  );
  expect(api.get).toHaveBeenCalledWith(dispatch + '/receipt');
  expect(document.querySelector('#nfce-preview')?.textContent).toContain(
    'Protocolo 123',
  );
});
it('does not print another sale even when the key matches', async () => {
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce(authorized)
    .mockResolvedValue({
      id: 'doc',
      saleId: 'other',
      signedXml,
      protocol: '123',
    });
  mount(<NfceStatus {...ready} />);
  await vi.waitFor(() => expect(button('Visualizar DANFE')).toBeTruthy());
  button('Visualizar DANFE')!.click();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Não foi possível validar'),
  );
  expect(document.querySelector('#nfce-preview')).toBeNull();
});
it('requests only the fiscal cancellation after explicit confirmation and polls the pending event', async () => {
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce(authorized)
    .mockResolvedValue({ ...authorized, cancelStatus: 'pending' });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  mount(<NfceStatus {...ready} cancel />);
  await vi.waitFor(() => expect(button('Cancelar NFC-e')).toBeTruthy());
  button('Cancelar NFC-e')!.click();
  await vi.waitFor(() => expect(host.querySelector('textarea')).toBeTruthy());
  const reason = host.querySelector('textarea')!;
  const value = 'Mercadoria permanece na loja';
  Object.getOwnPropertyDescriptor(
    HTMLTextAreaElement.prototype,
    'value',
  )!.set!.call(reason, value);
  reason.dispatchEvent(new Event('input', { bubbles: true }));
  await vi.waitFor(() => expect(button('Confirmar em')?.disabled).toBe(false));
  button('Confirmar em')!.click();
  expect(post).not.toHaveBeenCalled();
  host.querySelector<HTMLInputElement>('[type=checkbox]')!.click();
  button('Confirmar em')!.click();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Cancelamento · Aguardando envio'),
  );
  expect(post).toHaveBeenCalledExactlyOnceWith(dispatch + '/cancellation', {
    reason: value,
    goodsNotDispatched: true,
    id: expect.stringMatching(/-7...-/),
  });
  expect(button('Cancelar NFC-e')).toBeUndefined();
  expect(button('Visualizar DANFE')).toBeUndefined();
});
it.each([
  { ...authorized, authorizer: 'other' },
  {
    ...authorized,
    cancelStatus: 'cancelled',
    status: 'cancelled',
    cancelProtocol: '998',
  },
])('keeps XML available without offering an invalid action', async (job) => {
  vi.spyOn(api, 'get').mockResolvedValue(job);
  const raw = vi
    .spyOn(clientApi, 'rawRequest')
    .mockResolvedValue(new Response(signedXml));
  const click = vi
    .spyOn(HTMLAnchorElement.prototype, 'click')
    .mockImplementation(() => {});
  const original = URL.createObjectURL;
  URL.createObjectURL = () => 'blob:test';
  try {
    mount(<NfceStatus {...ready} cancel />);
    await vi.waitFor(() => expect(host.textContent).toContain('Protocolo 123'));
    expect(button('Cancelar NFC-e')).toBeUndefined();
    expect(button('Visualizar DANFE')).toBeUndefined();
    button('Baixar XML')!.click();
    await vi.waitFor(() => expect(click).toHaveBeenCalledTimes(1));
    expect(raw).toHaveBeenCalledWith(base + '/simulation/documents/doc/xml');
    expect((click.mock.contexts[0] as HTMLAnchorElement).download).toBe(
      'doc.xml',
    );
  } finally {
    URL.createObjectURL = original;
  }
});
