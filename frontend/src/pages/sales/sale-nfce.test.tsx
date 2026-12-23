import type { ReactNode } from 'react';
import * as clientApi from '@/api/client';
import { api, ApiError } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { RequestSaleDocument, SaleDocumentStatus } from './sale-nfce';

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
    <RequestSaleDocument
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
it('stops reservation retries when numbering needs review', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    issuer: { state: 'SP', stateRegistration: 'test', municipality: '3550308' },
    certificate: { validUntil: '2099-01-01' },
    series: [{ model: 65, environment: 'homologation', series: 1, id: 's' }],
  });
  const detail = 'Confira as vendas e a numeração do emitente.';
  const post = vi.spyOn(api, 'post').mockRejectedValue(
    new ApiError(409, { status: 409, code: 'numbering_review_required', detail }),
  );
  mount(
    <RequestSaleDocument
      {...props}
      payments={[{ kind: 'cash' }]}
      destination="SP"
      saleId="sale"
    />,
  );
  await vi.waitFor(() => expect(button('Preparar')).toBeTruthy());
  button('Preparar')!.click();
  await vi.waitFor(() => expect(host.querySelector('form')).toBeTruthy());
  const form = host.querySelector('form')!;
  form.querySelector('select')!.value = 's';
  for (const el of form.querySelectorAll('input'))
    el.value = el.name === 'zip' ? '01001000' : 'Teste';
  form.requestSubmit();
  await vi.waitFor(() => expect(host.textContent).toContain(detail));
  expect(form.querySelector('fieldset')?.disabled).toBe(true);
  form.requestSubmit();
  expect(post).toHaveBeenCalledTimes(1);
  expect(props.refresh).not.toHaveBeenCalled();
});
it('signs without dispatching', async () => {
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  mount(<SaleDocumentStatus {...props} id="doc" status="requested" issue />);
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
it('shows a restored reservation warning without signing again or dispatching', async () => {
  const detail = 'Reserva restaurada. Confira a chave e recupere o XML original.';
  const post = vi.spyOn(api, 'post').mockRejectedValue(
    new ApiError(409, { status: 409, code: 'reservation_review_required', detail }),
  );
  mount(<SaleDocumentStatus {...props} id="doc" status="requested" issue />);
  await vi.waitFor(() => expect(button('Assinar')).toBeTruthy());
  button('Assinar')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain(detail));
  expect(button('Assinar')?.disabled).toBe(true);
  button('Assinar')!.click();
  expect(button('Enviar')).toBeUndefined();
  expect(post).toHaveBeenCalledTimes(1);
});
it('dispatches only after confirmation and reads the external protocol', async () => {
  vi.spyOn(api, 'get')
    .mockRejectedValueOnce(new ApiError(404, { status: 404 }))
    .mockResolvedValue({ status: 'authorized', protocol: '123', attempts: 1 });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  mount(<SaleDocumentStatus {...props} id="doc" status="validated" issue />);
  await vi.waitFor(() => expect(button('Enviar')).toBeTruthy());
  expect(post).not.toHaveBeenCalled();
  button('Enviar')!.click();
  await vi.waitFor(() => expect(host.textContent).toContain('Protocolo 123'));
  expect(post).toHaveBeenCalledExactlyOnceWith(dispatch);
  expect(button('Enviar')).toBeUndefined();
});
it('keeps read-only access when the user cannot issue', async () => {
  vi.spyOn(api, 'get').mockRejectedValue(new ApiError(404, { status: 404 }));
  mount(
    <SaleDocumentStatus {...props} id="doc" status="validated" issue={false} />,
  );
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
  vi.spyOn(api, 'get').mockResolvedValueOnce(authorized).mockResolvedValue({
    id: 'doc',
    saleId: 'sale',
    signedXml,
    protocol: '123',
  });
  mount(<SaleDocumentStatus {...ready} />);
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
  vi.spyOn(api, 'get').mockResolvedValueOnce(authorized).mockResolvedValue({
    id: 'doc',
    saleId: 'other',
    signedXml,
    protocol: '123',
  });
  mount(<SaleDocumentStatus {...ready} />);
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
  mount(<SaleDocumentStatus {...ready} cancel />);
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
    mount(<SaleDocumentStatus {...ready} cancel />);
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

const invoiceProfile = {
  issuer: { state: 'SP', municipality: '3550308', stateRegistration: 'test' },
  certificate: { validUntil: '2099-01-01' },
  series: [
    { model: 55, series: 1, id: 'central', environment: 'homologation' },
    { model: 65, id: 'retail', series: 2, environment: 'homologation' },
  ],
};
const invoiceProps = {
  ...props,
  saleId: 'sale',
  destination: 'MG',
  payments: [{ kind: 'cash' }],
  buyer: { name: 'Cliente teste', document: '00000000000000', freight: false },
};
it.each(['taxpayer', 'exempt', 'consumer'])(
  'creates interstate model 55 for %s with the sold line reference',
  async (recipient) => {
    vi.spyOn(api, 'get').mockResolvedValue(invoiceProfile);
    const post = vi.spyOn(api, 'post').mockResolvedValue({ id: 'doc' });
    mount(
      <RequestSaleDocument
        {...invoiceProps}
        retail={false}
        recipient={recipient}
        retained={[{ id: 'line', name: 'Item' }]}
      />,
    );
    await vi.waitFor(() => expect(button('Preparar NF-e')).toBeTruthy());
    button('Preparar NF-e')!.click();
    await vi.waitFor(() => expect(host.querySelector('form')).toBeTruthy());
    const form = host.querySelector('form')!;
    expect(form.querySelector('option[value="9"]')).toBeNull();
    expect(form.querySelector('option[value="retail"]')).toBeNull();
    expect(!!form.querySelector('[name=registration]')).toBe(
      recipient === 'taxpayer',
    );
    expect(!!form.querySelector('[name=final]')).toBe(recipient !== 'consumer');
    const values: Record<string, string> = {
      series: 'central',
      zip: '01001000',
      'buyer-zip': '30110001',
      'buyer-municipality': '3106200',
      registration: '123456789',
      final: 'no',
      freightMode: '0',
      'line-basis': '12',
      'line-rate': '18',
      'line-substituteAmount': '1',
      'line-retainedAmount': '1.16',
    };
    for (const field of form.querySelectorAll<
      HTMLInputElement | HTMLSelectElement
    >('input,select'))
      field.value = values[field.name] ?? 'Teste';
    expect(form.checkValidity()).toBe(true);
    form.requestSubmit();
    await vi.waitFor(() => expect(props.refresh).toHaveBeenCalledWith('doc'));
    expect(post).toHaveBeenCalledExactlyOnceWith(
      base + '/simulation/documents',
      expect.objectContaining({
        model: '55',
        recipient,
        destination: 'MG',
        seriesId: 'central',
        nfe: expect.objectContaining({
          freightMode: 0,
          finalConsumer: recipient === 'consumer',
          stateRegistration: recipient === 'taxpayer' ? '123456789' : null,
          customerAddress: expect.objectContaining({
            municipality: '3106200',
            zip: '30110001',
          }),
          retained: [
            {
              saleItemId: 'line',
              basis: 12,
              rate: 18,
              substituteAmount: 1,
              retainedAmount: 1.16,
            },
          ],
        }),
      }),
    );
  },
);
it('requires an identified buyer when retail is unavailable', async () => {
  mount(
    <RequestSaleDocument {...invoiceProps} retail={false} buyer={undefined} />,
  );
  await vi.waitFor(() => expect(host.textContent).toContain('CPF ou CNPJ'));
  expect(button('Preparar')).toBeUndefined();
});
it('offers both models for an identified consumer and clears fields on a model change', async () => {
  vi.spyOn(api, 'get').mockResolvedValue(invoiceProfile);
  mount(
    <RequestSaleDocument
      {...invoiceProps}
      destination="SP"
      buyer={{ document: '00000000000', freight: false }}
    />,
  );
  await vi.waitFor(() => expect(host.querySelector('select')).toBeTruthy());
  const select = host.querySelector('select')!;
  select.value = '55';
  select.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(button('Preparar NF-e')).toBeTruthy());
  button('Preparar NF-e')!.click();
  await vi.waitFor(() =>
    expect(host.querySelector('option[value="9"]')).toBeTruthy(),
  );
  select.value = '65';
  select.dispatchEvent(new Event('change', { bubbles: true }));
  await vi.waitFor(() => expect(button('Preparar NFC-e')).toBeTruthy());
  expect(host.querySelector('[name=freightMode]')).toBeNull();
});
it('keeps retail cancellation and printing away from model 55', async () => {
  vi.spyOn(api, 'get').mockResolvedValue(authorized);
  mount(<SaleDocumentStatus {...ready} cancel model="55" />);
  await vi.waitFor(() => expect(host.textContent).toContain('Protocolo 123'));
  expect(button('Visualizar DANFE')).toBeUndefined();
  expect(button('Cancelar NFC-e')).toBeUndefined();
  expect(button('Baixar XML')).toBeTruthy();
});

it('shows the A4 controls for a matching invoice dispatch', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    ...authorized,
    authorizer: 'SP',
    model: '55',
    documentId: 'doc',
    environment: 'homologation',
  });
  mount(<SaleDocumentStatus {...ready} manage model="55" />);
  await vi.waitFor(() => expect(button('Visualizar DANFE A4')).toBeTruthy());
  expect(button('Cancelar NFC-e')).toBeUndefined();
  expect(button('Cancelar NF-e')).toBeUndefined();
  expect(button('Emitir CC-e')).toBeTruthy();
});
