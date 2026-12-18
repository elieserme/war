import type { ReactNode } from 'react';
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
