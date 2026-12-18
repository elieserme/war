import { createPortal } from 'react-dom';
import { Button } from '@/components/ui/button';

// Code 128, set C. Each symbol alternates bar and space widths in modules.
const widths =
  '212222 222122 222221 121223 121322 131222 122213 122312 132212 221213 221312 231212 112232 122132 122231 113222 123122 123221 223211 221132 221231 213212 223112 312131 311222 321122 321221 312212 322112 322211 212123 212321 232121 111323 131123 131321 112313 132113 132311 211313 231113 231311 112133 112331 132131 113123 113321 133121 313121 211331 231131 213113 213311 213131 311123 311321 331121 312113 312311 332111 314111 221411 431111 111224 111422 121124 121421 141122 141221 112214 112412 122114 122411 142112 142211 241211 221114 413111 241112 134111 111242 121142 121241 114212 124112 124211 411212 421112 421211 212141 214121 412121 111143 111341 131141 114113 114311 411113 411311 113141 114131 311141 411131 211412 211214 211232 2331112'.split(
    ' ',
  );
export function barcode(key: string) {
  if (!/^\d{44}$/.test(key)) throw new Error('Chave inválida');
  const codes = key.match(/../g)!.map(Number);
  const check = codes.reduce((sum, c, i) => sum + (i + 1) * c, 105) % 103;
  let x = 10,
    path = '';
  for (const code of [105, ...codes, check, 106]) {
    Array.from(widths[code], Number).forEach((w, i) => {
      if (i % 2 === 0) path += 'M' + x + ' 0h' + w + 'v40h-' + w + 'z';
      x += w;
    });
  }
  return { path, width: x + 10 };
}
export function readInvoice(xml: string, key: string, protocol: string) {
  const doc = new DOMParser().parseFromString(xml, 'application/xml');
  const text = (selector: string, root: Document | Element = doc) =>
    root.querySelector(selector)?.textContent?.trim() ?? '';
  const info = doc.querySelector('nfeProc > NFe > infNFe');
  if (
    doc.querySelector('parsererror') ||
    doc.documentElement.localName !== 'nfeProc' ||
    doc.documentElement.namespaceURI !== 'http://www.portalfiscal.inf.br/nfe' ||
    !info ||
    info.getAttribute('Id') !== 'NFe' + key ||
    text('ide mod') !== '55' ||
    text('ide tpAmb') !== '2' ||
    text('infProt tpAmb') !== '2' ||
    text('infProt chNFe') !== key ||
    !protocol ||
    text('infProt nProt') !== protocol ||
    !['100', '150'].includes(text('infProt cStat')) ||
    !text('infProt digVal') ||
    text('infProt digVal') !== text('Signature Reference DigestValue')
  )
    throw new Error('Arquivo incompatível com a autorização.');
  const address = (tag: string) =>
    ['xLgr', 'nro', 'xBairro', 'xMun', 'UF', 'CEP']
      .map((k) => text(tag + ' ' + k))
      .filter(Boolean)
      .join(' · ');
  const money = (s: string) =>
    Number(s || 0).toLocaleString('pt-BR', {
      minimumFractionDigits: 2,
      maximumFractionDigits: 2,
    });
  const lines = Array.from(info.querySelectorAll('det'), (item) =>
    ['cProd', 'xProd', 'NCM', 'CFOP', 'uCom', 'qCom', 'vUnCom', 'vProd'].map(
      (k) => text('prod ' + k, item),
    ),
  );
  if (!lines.length || !text('ICMSTot vNF'))
    throw new Error('Itens ou totais ausentes.');
  return {
    key,
    protocol,
    bars: barcode(key),
    number: text('ide nNF'),
    series: text('ide serie'),
    date: text('ide dhEmi'),
    nature: text('ide natOp'),
    issued: text('infProt dhRecbto'),
    issuer: text('emit xNome'),
    cnpj: text('emit CNPJ'),
    ie: text('emit IE'),
    origin: address('enderEmit'),
    recipient: text('dest xNome'),
    document: text('dest CNPJ') || text('dest CPF'),
    destination: address('enderDest'),
    freight: text('transp modFrete'),
    lines,
    totals: Object.entries({
      vProd: 'Produtos',
      vDesc: 'Desconto',
      vFrete: 'Frete',
      vOutro: 'Despesas',
      vBC: 'Base ICMS',
      vICMS: 'ICMS',
      vST: 'ICMS ST',
      vIPI: 'IPI',
      vNF: 'Total NF-e',
    }).map(([k, label]) => [label, money(text('ICMSTot ' + k))]),
  };
}
export function Danfe({
  data: d,
  close,
}: {
  data: ReturnType<typeof readInvoice>;
  close: () => void;
}) {
  return createPortal(
    <div
      id="danfe55"
      className="fixed inset-0 z-[200] overflow-auto bg-white text-black"
    >
      <style>{`
#danfe55 article{font:11px/1.35 Arial,sans-serif;max-width:190mm;margin:6mm auto;overflow-wrap:anywhere}
#danfe55 article section,#danfe55 td,#danfe55 th{border:1px solid #333;padding:4px}
#danfe55 table{width:100%;border-collapse:collapse;font-size:10px}
#danfe55 tr,#danfe55 section{break-inside:avoid}
#danfe55 thead{display:table-header-group}
@media print{@page{size:A4 portrait;margin:10mm}body>:not(#danfe55){display:none!important}#danfe55{position:static;overflow:visible}#danfe55 article{margin:0}}
`}</style>
      <article>
        <div className="mb-4 flex justify-between print:hidden">
          <Button onClick={close}>Fechar</Button>
          <Button onClick={() => window.print()}>Imprimir A4</Button>
        </div>
        <h2 className="text-center text-base font-bold">
          DANFE · HOMOLOGAÇÃO · SEM VALOR FISCAL
        </h2>
        <div className="grid grid-cols-2">
          <section>
            <strong>{d.issuer}</strong>
            <p>{d.origin}</p>CNPJ {d.cnpj} · IE {d.ie}
            <p>
              NF-e {d.number} · Série {d.series} · Saída
            </p>
            Emissão {d.date}
          </section>
          <section className="text-center">
            <svg
              role="img"
              aria-label="Código de barras da chave"
              viewBox={'0 0 ' + d.bars.width + ' 40'}
            >
              <path d={d.bars.path} />
            </svg>
            Chave de acesso<p>{d.key.match(/.{4}/g)?.join(' ')}</p>
          </section>
        </div>
        <section>
          Natureza da operação · {d.nature}
          <br />
          Protocolo de autorização · {d.protocol} · {d.issued}
        </section>
        <section>
          <strong>Destinatário</strong> · {d.recipient} · {d.document}
          <br />
          {d.destination}
        </section>
        <section className="grid grid-cols-3 gap-1">
          {d.totals.map(([k, v]) => (
            <div key={k}>
              {k} · <strong>R$ {v}</strong>
            </div>
          ))}
        </section>
        <section>Modalidade do frete · {d.freight}</section>
        <table>
          <thead>
            <tr>
              {[
                'Código',
                'Descrição',
                'NCM',
                'CFOP',
                'Un.',
                'Qtde.',
                'Unitário',
                'Total',
              ].map((h) => (
                <th key={h}>{h}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {d.lines.map((row, i) => (
              <tr key={i}>
                {row.map((v, j) => (
                  <td key={j}>{v}</td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </article>
    </div>,
    document.body,
  );
}
