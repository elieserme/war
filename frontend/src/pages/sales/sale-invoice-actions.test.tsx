import * as client from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { barcode, readInvoice } from './sale-danfe';
import { InvoiceActions } from './sale-invoice-actions';

const key = '35' + '0'.repeat(18) + '55' + '1'.repeat(22);
const xml = `<nfeProc xmlns="http://www.portalfiscal.inf.br/nfe" versao="4.00"><NFe><infNFe Id="NFe${key}">
<ide><mod>55</mod><tpAmb>2</tpAmb><nNF>10</nNF></ide>
<det><prod><xProd>Produto de teste</xProd><vProd>17.50</vProd></prod></det>
<total><ICMSTot><vNF>17.50</vNF></ICMSTot></total></infNFe>
<Signature xmlns="http://www.w3.org/2000/09/xmldsig#"><SignedInfo><Reference><DigestValue>abc</DigestValue></Reference></SignedInfo></Signature></NFe>
<protNFe><infProt><tpAmb>2</tpAmb><chNFe>${key}</chNFe><nProt>123</nProt><digVal>abc</digVal><cStat>100</cStat></infProt></protNFe></nfeProc>`;
const job = {
  authorizer: 'SP',
  status: 'authorized',
  protocol: '123',
  accessKey: key,
};
const host = document.createElement('div');
const url = '/homologation/dispatches/document';
const refresh = vi.fn(async () => {});
let root: Root | undefined;
function mount(overrides: Partial<Parameters<typeof InvoiceActions>[0]> = {}) {
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      <InvoiceActions
        job={job}
        url={url}
        manage
        cancel
        refresh={refresh}
        {...overrides}
      />
    </QueryClientProvider>,
  );
}
afterEach(() => {
  root?.unmount();
  root = undefined;
  host.remove();
  refresh.mockClear();
});
const button = (text: string) =>
  Array.from(host.querySelectorAll('button')).find(
    (b) => b.textContent === text,
  );
it('renders the original item and authorization in the A4 preview', async () => {
  const request = vi
    .spyOn(client, 'rawRequest')
    .mockResolvedValue(new Response(xml));
  mount({ manage: false, cancel: false });
  await vi.waitFor(() => expect(button('Visualizar DANFE A4')).toBeTruthy());
  expect(button('Emitir CC-e')).toBeUndefined();
  button('Visualizar DANFE A4')!.click();
  await vi.waitFor(() =>
    expect(document.querySelector('#danfe55')?.textContent).toContain(
      'Produto de teste',
    ),
  );
  expect(document.querySelector('#danfe55')?.textContent).toContain('17,50');
  expect(request).toHaveBeenCalledExactlyOnceWith(url + '/processed');
  expect(barcode(key).width).toBe(297);
});
it('rejects a different key, digest, protocol or environment', () => {
  for (const invalid of [
    xml.replace('>2<', '>1<'),
    xml.replace('>123<', '>987<'),
    xml.replace('>abc<', '>bad<'),
    xml.replace(key, '0'.repeat(44)),
  ])
    expect(() => readInvoice(invalid, key, '123')).toThrow();
});
it.each([
  ['Emitir CC-e', 'correct'],
  ['Cancelar NF-e', 'cancel'],
  ['Consultar pela chave', 'recheck'],
])('requires an explicit confirmation for %s', async (label, action) => {
  const post = vi.spyOn(client.api, 'post').mockResolvedValue({});
  mount({
    job:
      action === 'recheck'
        ? { ...job, status: 'review', canRecheck: true }
        : job,
  });
  await vi.waitFor(() => expect(button(label)).toBeTruthy());
  button(label)!.click();
  await vi.waitFor(() => expect(host.querySelector('textarea')).toBeTruthy());
  const reason = 'Solicitacao para teste de homologacao';
  host.querySelector('textarea')!.value = reason;
  button('Confirmar em homologação')!.click();
  expect(post).not.toHaveBeenCalled();
  host.querySelector('input')!.click();
  button('Confirmar em homologação')!.click();
  await vi.waitFor(() => expect(refresh).toHaveBeenCalledOnce());
  expect(post).toHaveBeenCalledExactlyOnceWith(
    url + (action === 'recheck' ? '/recheck' : '/invoice-events'),
    {
      id: expect.stringMatching(/-7...-/),
      reason,
      ...(action === 'recheck'
        ? {}
        : { action, goodsNotDispatched: action === 'cancel' }),
    },
  );
});
it('blocks printing and new events while a cancellation is unresolved', async () => {
  mount({
    job: {
      ...job,
      events: [
        {
          action: 'nfe_cancel',
          revision: 3,
          status: 'lookup',
          createdAt: '2026-12-18',
        },
      ],
    },
  });
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Consultando a chave'),
  );
  expect(button('Visualizar DANFE A4')).toBeUndefined();
  expect(button('Cancelar NF-e')).toBeUndefined();
  expect(button('Emitir CC-e')).toBeUndefined();
  expect(button('XML com protocolo')).toBeTruthy();
});
