import type { ReactNode } from 'react';
import * as client from '@/api/client';
import { api } from '@/api/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, expect, it, vi } from 'vitest';
import { ArchiveService, Declaration } from './sale-dps';

const host = document.createElement('div');
let root: Root;
const base = '/fiscal/establishments/store';
const docs = base + '/simulation/documents';
const refresh = vi.fn();
const archive = {
  base,
  refresh,
  saleId: 'sale',
  serviceOrderId: 'order',
  context: {
    recipient: 'consumer',
    destination: 'SP',
    municipality: '3550308',
  },
  codes: ['140101'],
};
const doc = { base, refresh, id: 'document', status: 'requested', issue: true };
async function mount(body: ReactNode) {
  document.body.append(host);
  root = createRoot(host);
  root.render(
    <QueryClientProvider client={new QueryClient()}>
      {body}
    </QueryClientProvider>,
  );
  await vi.waitFor(() => expect(host.textContent).not.toBe(''));
}
afterEach(() => {
  root.unmount();
  host.remove();
  refresh.mockClear();
});
it('archives the OS by its ID without including goods or a sales ID', async () => {
  const post = vi.spyOn(api, 'post').mockResolvedValue({ id: 'new' });
  await mount(<ArchiveService {...archive} />);
  expect(post).not.toHaveBeenCalled();
  host.querySelector('button')!.click();
  await vi.waitFor(() => expect(refresh).toHaveBeenCalledWith('new'));
  expect(post).toHaveBeenCalledExactlyOnceWith(docs, {
    id: expect.stringMatching(/-7...-/),
    model: 'nfse',
    serviceOrderId: 'order',
    ...archive.context,
  });
});
it('rejects a mix of national service codes', async () => {
  await mount(<ArchiveService {...archive} codes={['140101', '140102']} />);
  expect(host.querySelector('button')).toBeNull();
  expect(host.textContent).toContain('único código nacional');
});
it.each(['mei', 'simples_nacional'])(
  'signs %s only after confirmation and replays the same request after a lost reply',
  async (regime) => {
    const post = vi
      .spyOn(api, 'post')
      .mockRejectedValueOnce(new TypeError())
      .mockResolvedValue({});
    await mount(<Declaration {...doc} regime={regime} />);
    const form = host.querySelector('form')!;
    form.querySelector<HTMLInputElement>('[name=series]')!.value = '12';
    form.querySelector<HTMLInputElement>('[name=number]')!.value = '345';
    form.requestSubmit();
    expect(post).not.toHaveBeenCalled();
    form.querySelector<HTMLInputElement>('[name=confirm]')!.checked = true;
    form.requestSubmit();
    await vi.waitFor(() =>
      expect(host.querySelector('[role=alert]')).toBeTruthy(),
    );
    form.requestSubmit();
    await vi.waitFor(() => expect(refresh).toHaveBeenCalledWith('document'));
    expect(post).toHaveBeenCalledTimes(2);
    expect(post.mock.calls[0]).toEqual(post.mock.calls[1]);
    expect(post).toHaveBeenCalledWith(docs + '/document/dps', {
      series: 12,
      number: 345,
      assessmentMode: regime === 'mei' ? null : 1,
      id: expect.stringMatching(/-7...-/),
    });
  },
);
it('does not let readers sign a declaration', async () => {
  await mount(<Declaration {...doc} issue={false} regime="mei" />);
  expect(host.querySelector('form')).toBeNull();
});
it('distinguishes a signed declaration from authorization', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    id: 'document',
    environment: 'restricted',
    status: 'dps_signed',
    enabled: false,
  });
  await mount(<Declaration {...doc} status="dps_signed" numberId="DPS123" />);
  expect(host.textContent).toContain('Sem transmissão ou autorização');
  expect(host.textContent).toContain('DPS123');
  expect(host.querySelector('button')?.textContent).toBe('Baixar DPS assinada');
});
const path = base + '/homologation/nfse/document';
const reply = {
  id: 'document',
  environment: 'restricted',
  status: 'dps_signed',
  enabled: true,
  attempts: 0,
};
const button = (s: string) =>
  Array.from(host.querySelectorAll('button')).find((b) => b.textContent === s);
it('enqueues only after confirmation and never labels the queue as authorization', async () => {
  const get = vi
    .spyOn(api, 'get')
    .mockResolvedValueOnce(reply)
    .mockResolvedValue({ ...reply, status: 'nfse_pending' });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  await mount(<Declaration {...doc} status="dps_signed" />);
  await vi.waitFor(() => expect(button('Preparar envio à Sefin')).toBeTruthy());
  expect(get).toHaveBeenCalledWith(path);
  button('Preparar envio à Sefin')!.click();
  await vi.waitFor(() => expect(host.querySelector('form')).toBeTruthy());
  host.querySelector('form')!.requestSubmit();
  expect(post).not.toHaveBeenCalled();
  host.querySelector<HTMLInputElement>('[name=confirm]')!.checked = true;
  host.querySelector('form')!.requestSubmit();
  await vi.waitFor(() => expect(host.textContent).toContain('Na fila'));
  expect(post).toHaveBeenCalledExactlyOnceWith(path);
  expect(button('Baixar XML da NFS-e')).toBeUndefined();
  expect(button('Baixar DANFSe em PDF')).toBeUndefined();
});
it('offers a lookup-only recovery to a manager', async () => {
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce({
      ...reply,
      status: 'nfse_review',
      canRecheck: true,
    })
    .mockResolvedValue({ ...reply, status: 'nfse_lookup' });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  await mount(<Declaration {...doc} status="nfse_review" manage />);
  await vi.waitFor(() => expect(button('Consultar pela DPS')).toBeTruthy());
  button('Consultar pela DPS')!.click();
  await vi.waitFor(() => expect(host.querySelector('form')).toBeTruthy());
  host.querySelector<HTMLInputElement>('[name=confirm]')!.checked = true;
  host.querySelector<HTMLInputElement>('[name=reason]')!.value =
    'Consultar retorno da nota';
  host.querySelector('form')!.requestSubmit();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Aguardando confirmação'),
  );
  expect(post).toHaveBeenCalledExactlyOnceWith(path + '/recheck', {
    reason: 'Consultar retorno da nota',
    id: expect.stringMatching(/-7...-/),
  });
});
it('keeps the two XML downloads separate on restricted authorization', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    ...reply,
    status: 'nfse_authorized',
    number: '7',
    key: 'test-key',
  });
  await mount(<Declaration {...doc} status="nfse_authorized" issue={false} />);
  await vi.waitFor(() => expect(host.textContent).toContain('NFS-e 7'));
  expect(button('Baixar DPS assinada')).toBeTruthy();
  expect(button('Baixar XML da NFS-e')).toBeTruthy();
  expect(button('Preparar envio à Sefin')).toBeUndefined();
});
it('does not show an unrelated authorization', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    ...reply,
    status: 'nfse_authorized',
    id: 'other',
    key: 'foreign',
  });
  await mount(<Declaration {...doc} status="nfse_lookup" />);
  await vi.waitFor(() =>
    expect(host.querySelector('[role=alert]')).toBeTruthy(),
  );
  expect(host.textContent).not.toContain('foreign');
  expect(button('Baixar XML da NFS-e')).toBeUndefined();
  expect(button('Baixar DANFSe em PDF')).toBeUndefined();
});
it('requires a reason and explicit confirmation before requesting cancellation', async () => {
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce({
      ...reply,
      status: 'nfse_authorized',
      key: 'test-key',
      number: '7',
      canCancel: true,
    })
    .mockResolvedValue({
      ...reply,
      status: 'nfse_cancel_pending',
      key: 'test-key',
      number: '7',
    });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  await mount(<Declaration {...doc} status="nfse_authorized" manage />);
  await vi.waitFor(() => expect(button('Cancelar NFS-e')).toBeTruthy());
  button('Cancelar NFS-e')!.click();
  await vi.waitFor(() => expect(host.querySelector('select')).toBeTruthy());
  const form = host.querySelector('form')!;
  host.querySelector<HTMLSelectElement>('[name=code]')!.value = '2';
  const reason = 'Serviço não prestado no teste';
  host.querySelector<HTMLInputElement>('[name=reason]')!.value = reason;
  form.requestSubmit();
  expect(post).not.toHaveBeenCalled();
  host.querySelector<HTMLInputElement>('[name=confirm]')!.checked = true;
  form.requestSubmit();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Cancelamento na fila'),
  );
  expect(post).toHaveBeenCalledExactlyOnceWith(path + '/cancellation', {
    id: expect.stringMatching(/-7...-/),
    reason,
    code: 2,
    key: 'test-key',
  });
  expect(button('Baixar XML do cancelamento')).toBeUndefined();
});
it('retains invoice and event after cancellation without offering another send', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    ...reply,
    status: 'nfse_cancelled',
    key: 'test-key',
    number: '7',
  });
  await mount(<Declaration {...doc} status="nfse_cancelled" manage />);
  await vi.waitFor(() =>
    expect(button('Baixar XML do cancelamento')).toBeTruthy(),
  );
  expect(button('Baixar XML da NFS-e')).toBeTruthy();
  expect(button('Cancelar NFS-e')).toBeUndefined();
});
it('sends a confirmed correction against the current key and keeps the original accessible during review', async () => {
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce({
      ...reply,
      status: 'nfse_authorized',
      canReplace: true,
      canCancel: true,
      key: 'original',
      number: '7',
    })
    .mockResolvedValue({
      ...reply,
      status: 'nfse_link_review',
      canRecheck: true,
      key: 'original',
      number: '7',
    });
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  await mount(<Declaration {...doc} status="nfse_authorized" manage />);
  await vi.waitFor(() => expect(button('Substituir NFS-e')).toBeTruthy());
  button('Substituir NFS-e')!.click();
  await vi.waitFor(() =>
    expect(button('Assinar e enviar substituição')).toBeTruthy(),
  );
  const change = {
    series: 1,
    number: 888,
    description: 'Reparo da bomba',
    reason: 'Corrigir descrição do serviço',
  };
  for (const [name, value] of Object.entries(change))
    host.querySelector<HTMLInputElement>('[name=' + name + ']')!.value =
      String(value);
  host.querySelector('form')!.requestSubmit();
  expect(post).not.toHaveBeenCalled();
  host.querySelector<HTMLInputElement>('[name=confirm]')!.checked = true;
  host.querySelector('form')!.requestSubmit();
  await vi.waitFor(() =>
    expect(button('Consultar evento de substituição')).toBeTruthy(),
  );
  expect(post).toHaveBeenCalledExactlyOnceWith(path + '/replacement', {
    ...change,
    originalKey: 'original',
    id: expect.stringMatching(/-7...-/),
  });
  expect(button('Baixar XML da NFS-e')).toBeTruthy();
  expect(button('Cancelar NFS-e')).toBeUndefined();
});
it('keeps both invoices and the signed replacement event available', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    ...reply,
    status: 'nfse_authorized',
    key: 'new-key',
    originalKey: 'old-key',
    number: '8',
    canCancel: true,
  });
  await mount(<Declaration {...doc} status="nfse_authorized" manage />);
  await vi.waitFor(() =>
    expect(button('Baixar evento de substituição')).toBeTruthy(),
  );
  expect(button('Baixar DPS original')).toBeTruthy();
  expect(button('Baixar NFS-e original')).toBeTruthy();
  expect(button('Baixar XML da NFS-e')).toBeTruthy();
  expect(button('Substituir NFS-e')).toBeUndefined();
});
it('downloads current and replaced DANFSe PDFs using the key displayed for each', async () => {
  vi.spyOn(api, 'get').mockResolvedValue({
    ...reply,
    status: 'nfse_cancelled',
    key: 'current',
    originalKey: 'original',
    number: '8',
  });
  const read = vi.spyOn(client, 'rawRequest').mockImplementation(
    async () =>
      new Response('%PDF-1.4', {
        headers: { 'Content-Type': 'application/pdf' },
      }),
  );
  const names: string[] = [];
  const click = vi
    .spyOn(HTMLAnchorElement.prototype, 'click')
    .mockImplementation(function (this: HTMLAnchorElement) {
      names.push(this.download);
    });
  const before = URL.createObjectURL;
  URL.createObjectURL = () => 'blob:danfse';
  try {
    await mount(<Declaration {...doc} status="nfse_cancelled" issue={false} />);
    await vi.waitFor(() => expect(button('Baixar DANFSe em PDF')).toBeTruthy());
    button('Baixar DANFSe em PDF')!.click();
    await vi.waitFor(() => expect(names).toEqual(['DANFSe-current.pdf']));
    button('Baixar DANFSe original em PDF')!.click();
    await vi.waitFor(() =>
      expect(names).toEqual(['DANFSe-current.pdf', 'DANFSe-original.pdf']),
    );
    expect(read).toHaveBeenCalledWith(path + '/danfse.pdf', {
      query: { key: 'current' },
    });
    expect(read).toHaveBeenCalledWith(path + '/original/danfse.pdf', {
      query: { key: 'original' },
    });
  } finally {
    URL.createObjectURL = before;
    click.mockRestore();
    read.mockRestore();
  }
});
it('requires explicit confirmation and shows SMTP acceptance separately from delivery', async () => {
  const key = 'test-key';
  const recipient = 'fiscal@example.invalid';
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce({
      ...reply,
      status: 'nfse_authorized',
      mailEnabled: true,
      key,
    })
    .mockResolvedValueOnce([])
    .mockResolvedValue([
      {
        key,
        id: 'job',
        createdAt: '2026-12-18T15:00:00Z',
        attempts: 2,
        status: 'accepted',
      },
    ]);
  const post = vi.spyOn(api, 'post').mockResolvedValue({});
  await mount(<Declaration {...doc} status="nfse_authorized" manage />);
  await vi.waitFor(() =>
    expect(button('Enviar XML e PDF por e-mail')).toBeTruthy(),
  );
  button('Enviar XML e PDF por e-mail')!.click();
  await vi.waitFor(() =>
    expect(button('Confirmar envio por e-mail')).toBeTruthy(),
  );
  const form = host.querySelector('form')!;
  host.querySelector<HTMLInputElement>('[name=recipient]')!.value = recipient;
  form.requestSubmit();
  expect(post).not.toHaveBeenCalled();
  host.querySelector<HTMLInputElement>('[name=confirm]')!.checked = true;
  form.requestSubmit();
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Aceito pelo servidor SMTP'),
  );
  expect(host.textContent).toContain('não confirma a entrega');
  expect(post).toHaveBeenCalledExactlyOnceWith(path + '/mail', {
    key,
    recipient,
    id: expect.stringMatching(/-7...-/),
  });
  expect(button('Enviar XML e PDF por e-mail')).toBeUndefined();
});
it('keeps mail history after cancellation without offering a resend', async () => {
  vi.spyOn(api, 'get')
    .mockResolvedValueOnce({
      ...reply,
      status: 'nfse_cancelled',
      mailEnabled: true,
      hasMail: true,
      key: 'note',
    })
    .mockResolvedValue([
      {
        key: 'note',
        id: 'job',
        createdAt: '2026-12-18T15:00:00Z',
        attempts: 6,
        status: 'failed',
      },
    ]);
  await mount(<Declaration {...doc} status="nfse_cancelled" manage />);
  await vi.waitFor(() =>
    expect(host.textContent).toContain('Tentativas esgotadas'),
  );
  expect(button('Solicitar novo envio')).toBeUndefined();
});
