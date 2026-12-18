import { Input } from '@/components/ui/input';

export type Buyer = {
  document: string;
  name?: string | null;
  freight: boolean;
};
export type RetainedItem = { id: string; name: string };
const modes = [
  'Contratação pelo remetente',
  'Contratação pelo destinatário',
  'Contratação por terceiros',
  'Transporte próprio do remetente',
  'Transporte próprio do destinatário',
];
export function InvoiceFields({
  buyer,
  destination,
  recipient,
  origin,
}: {
  buyer: Buyer;
  destination: string;
  recipient: string;
  origin: string;
}) {
  return (
    <fieldset className="space-y-2">
      <legend className="font-semibold">Destinatário · {destination}</legend>
      <p>
        {buyer.name} · {buyer.document}
      </p>
      {Object.entries({
        name: 'Logradouro',
        number: 'Número',
        district: 'Bairro',
        city: 'Cidade',
        municipality: 'Município · código IBGE',
        zip: 'CEP (8 dígitos)',
      }).map(([key, label]) => (
        <label className="block" key={key}>
          {label}
          <Input
            required
            name={'buyer-' + key}
            pattern={
              key === 'zip'
                ? '[0-9]{8}'
                : key === 'municipality'
                  ? '[0-9]{7}'
                  : '.*\\S.*'
            }
          />
        </label>
      ))}
      {recipient === 'taxpayer' && (
        <label className="block">
          Inscrição estadual do destinatário
          <Input
            required
            name="registration"
            inputMode="numeric"
            pattern="[0-9]{2,14}"
          />
        </label>
      )}
      {recipient !== 'consumer' && (
        <label className="block">
          Consumidor final
          <select
            name="final"
            required
            defaultValue=""
            className="block w-full rounded-md border p-2"
          >
            <option value="">Selecione</option>
            <option value="yes">Sim</option>
            <option value="no">Não</option>
          </select>
        </label>
      )}
      <label className="block">
        Modalidade do frete
        <select
          name="freightMode"
          required
          defaultValue=""
          className="block w-full rounded-md border p-2"
        >
          <option value="">Selecione</option>
          {modes.map((m, i) => (
            <option value={i} key={m}>
              {i} · {m}
            </option>
          ))}
          {!buyer.freight && origin === destination && (
            <option value="9">9 · Sem transporte</option>
          )}
        </select>
      </label>
    </fieldset>
  );
}
export function invoiceLayout(
  value: (key: string) => string,
  recipient: string,
) {
  return {
    customerAddress: {
      name: value('buyer-name'),
      number: value('buyer-number'),
      district: value('buyer-district'),
      city: value('buyer-city'),
      municipality: value('buyer-municipality'),
      zip: value('buyer-zip'),
    },
    freightMode: Number(value('freightMode')),
    finalConsumer: recipient === 'consumer' || value('final') === 'yes',
    stateRegistration: recipient === 'taxpayer' ? value('registration') : null,
  };
}
const retainedFields = {
  basis: 'Base de cálculo (R$)',
  rate: 'Alíquota (%)',
  substituteAmount: 'ICMS do substituto (R$)',
  retainedAmount: 'ICMS retido (R$)',
};
export function RetainedFields({ items }: { items: RetainedItem[] }) {
  return items.map(({ id, name }, i) => (
    <fieldset key={id} className="space-y-2">
      <legend className="font-semibold">
        ICMS retido · {i + 1} · {name}
      </legend>
      {Object.entries(retainedFields).map(([key, label]) => (
        <label className="block" key={key}>
          {label}
          <Input
            type="number"
            required
            name={id + '-' + key}
            step={key === 'rate' ? '0.0001' : '0.01'}
            min={key === 'rate' ? '0.0001' : key === 'basis' ? '0.01' : '0'}
            max={key === 'rate' ? 100 : undefined}
          />
        </label>
      ))}
    </fieldset>
  ));
}
export function retainedLayout(
  value: (key: string) => string,
  items: RetainedItem[],
) {
  return items.map(({ id }) => ({
    saleItemId: id,
    ...Object.fromEntries(
      Object.keys(retainedFields).map((k) => [k, Number(value(id + '-' + k))]),
    ),
  }));
}

export type InvoiceArchive = {
  customerName?: string;
  customerDocument?: string;
  freight?: number;
  other?: number;
  total?: number;
  nfe?: {
    buyer?: { state: string; final: boolean; registration?: string };
    layout?: {
      customerAddress?: {
        name: string;
        number: string;
        district: string;
        city: string;
        zip: string;
        municipality: string;
      };
      freightMode?: number;
    };
  };
};
const currency = new Intl.NumberFormat('pt-BR', {
  style: 'currency',
  currency: 'BRL',
});
export function ArchivedBuyer({ snapshot }: { snapshot: InvoiceArchive }) {
  const layout = snapshot.nfe?.layout;
  const buyer = snapshot.nfe?.buyer;
  const address = layout?.customerAddress;
  if (!address) return null;
  return (
    <div className="space-y-1 rounded-md border p-2">
      <strong>Destinatário da NF-e</strong>
      <p>
        {snapshot.customerName} · {snapshot.customerDocument}
      </p>
      <p>
        {address.name}, {address.number} · {address.district} · {address.city}{' '}
        {buyer?.state} · CEP {address.zip}
      </p>
      {buyer?.registration && <p>IE {buyer.registration}</p>}
      {buyer && <p>Consumidor final · {buyer.final ? 'Sim' : 'Não'}</p>}
      <p>{modes[layout?.freightMode ?? 9] ?? 'Sem transporte'}</p>
      <p>
        Frete {currency.format(snapshot.freight ?? 0)} · Outras despesas{' '}
        {currency.format(snapshot.other ?? 0)}
      </p>
      {snapshot.total != null && <p>Total {currency.format(snapshot.total)}</p>}
    </div>
  );
}
