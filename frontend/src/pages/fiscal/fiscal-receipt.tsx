import { rawRequest } from '@/api/client';
import QRCode from 'qrcode';
import { createPortal } from 'react-dom';
import { Button } from '@/components/ui/button';

export async function receipt(xml: string, protocol: string, key: string) {
  const doc = new DOMParser().parseFromString(xml, 'application/xml');
  const read = (selector: string) =>
    doc.querySelector(selector)?.textContent?.trim() ?? '';
  if (
    doc.querySelector('parsererror') ||
    read('mod') !== '65' ||
    read('tpAmb') !== '2' ||
    doc.querySelector('infNFe')?.getAttribute('Id') !== 'NFe' + key ||
    !read('qrCode') ||
    !protocol
  )
    throw new Error('NFC-e incompleta ou incompatível com a homologação.');
  return {
    protocol,
    key,
    issuer: read('emit xNome'),
    cnpj: read('emit CNPJ'),
    number: read('nNF'),
    series: read('serie'),
    date: read('dhEmi'),
    total: read('ICMSTot vNF'),
    qr: await QRCode.toDataURL(read('qrCode')),
    items: Array.from(doc.querySelectorAll('det prod'), (p) =>
      ['xProd', 'qCom', 'uCom', 'vUnCom', 'vProd'].map(
        (tag) => p.querySelector(tag)?.textContent,
      ),
    ),
    payments: Array.from(doc.querySelectorAll('detPag'), (p) => [
      p.querySelector('tPag')?.textContent,
      p.querySelector('vPag')?.textContent,
    ]),
  };
}
export function Receipt({
  data,
  close,
}: {
  data: Awaited<ReturnType<typeof receipt>>;
  close: () => void;
}) {
  return createPortal(
    <div
      id="nfce-preview"
      className="fixed inset-0 z-[200] overflow-auto bg-white p-4 text-black"
    >
      <style>
        {
          '@media print { body > :not(#nfce-preview){display:none!important} #nfce-preview{position:static;overflow:visible;padding:0} }'
        }
      </style>
      <div className="mx-auto max-w-[76mm] space-y-3 text-sm">
        <div className="flex justify-between print:hidden">
          <Button onClick={close}>Fechar</Button>
          <Button onClick={() => window.print()}>Imprimir</Button>
        </div>
        <h2 className="text-center font-bold">
          DANFE NFC-e · HOMOLOGAÇÃO
          <br />
          SEM VALOR FISCAL
        </h2>
        <p>
          {data.issuer}
          <br />
          CNPJ {data.cnpj}
        </p>
        <p>
          Nº {data.number} · Série {data.series}
          <br />
          {data.date}
        </p>
        {data.items.map(([name, q, u, v, t], i) => (
          <div key={i}>
            {name}
            <br />
            {q} {u} × {v} = R$ {t}
          </div>
        ))}
        <strong>Total R$ {data.total}</strong>
        {data.payments.map(([code, value], i) => (
          <p key={i}>
            Pagamento ({code}) R$ {value}
          </p>
        ))}
        <p className="break-all">{data.key}</p>
        <img className="mx-auto" src={data.qr} alt="QR Code de consulta" />
        <p>Protocolo {data.protocol}</p>
      </div>
    </div>,
    document.body,
  );
}

export async function downloadXml(docsPath: string, id: string) {
  const response = await rawRequest(docsPath + '/' + id + '/xml');
  const a = document.createElement('a');
  a.href = URL.createObjectURL(await response.blob());
  a.download = id + '.xml';
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 30000);
}
