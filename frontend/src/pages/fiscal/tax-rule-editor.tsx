import { useState, type FormEvent } from 'react';
import { Button } from '@/components/ui/button';
import { date, describe, field, Parameters, recipients, regime, taxes } from './tax-rule-view';
import type { Component, Issuer, Policy, Rule, Scenario } from './tax-rule-view';

const states = 'AC AL AP AM BA CE DF ES GO MA MT MS MG PA PB PR PE PI RJ RN RS RO RR SC SP SE TO'.split(' ');
const lengths: Record<string, number> = { icms: 3, ipi: 2, pis: 2, cofins: 2, ibs_city: 3, ibs_state: 3, cbs: 3 };

function TaxFields({ tax, previous, service }: { tax: string; previous?: Component; service: boolean }) {
  const [enabled, enable] = useState(!!previous);
  const length = lengths[tax];
  return (
    <fieldset className="rounded-lg border p-3">
      <label className="flex items-center gap-2 font-medium">
        <input type="checkbox" name={tax} checked={enabled} onChange={event => enable(event.target.checked)} />
        {taxes[tax]}
      </label>
      <div hidden={!enabled}>
        <fieldset disabled={!enabled} className="mt-3 grid items-end gap-3 sm:grid-cols-3">
          <label>Código {taxes[tax]}
            <input className={field} name={tax + '-code'} required maxLength={length ?? 20}
              pattern={length ? '[0-9]{' + length + '}' : '.*\\S.*'} defaultValue={previous?.code} />
          </label>
          {(tax.startsWith('ibs_') || tax === 'cbs') &&
            <label>Classe tributária<input className={field} name={tax + '-class'} required pattern="[0-9]{6}" defaultValue={previous?.taxClass ?? ''} /></label>}
          <label>Alíquota (%)<input className={field} name={tax + '-rate'} inputMode="decimal" required defaultValue={previous?.rate} /></label>
          <label>Redução (%)<input className={field} name={tax + '-reduction'} inputMode="decimal" required defaultValue={previous?.reduction ?? 0} /></label>
          {!service && <>
            <label><input type="checkbox" name={tax + '-freight'} defaultChecked={previous?.includeFreight} /> Incluir frete</label>
            <label>Outras despesas
              <select className={field} name={tax + '-other'} required defaultValue={String(previous?.includeOther ?? '')}>
                <option value="">Selecione</option><option value="true">Incluir</option><option value="false">Excluir</option>
              </select>
            </label>
          </>}
        </fieldset>
      </div>
    </fieldset>
  );
}

function percentage(value: string) {
  return /^[0-9]+([.,][0-9]{1,6})?$/.test(value) ? Number(value.replace(',', '.')) : NaN;
}

type Props = {
  issuer: Issuer;
  previous?: Rule;
  seed?: Scenario;
  start?: string;
  busy: boolean;
  cancel: () => void;
  publish: (policy: Policy) => void;
  error: string;
};

export function RuleEditor({ issuer, previous, seed, start, busy, cancel, publish, error }: Props) {
  const prior = previous?.policy;
  const [operation, setOperation] = useState(prior?.scenario.operation ?? seed?.operation ?? 'sale');
  const [draft, review] = useState<Policy>();
  const [warning, warn] = useState('');
  const service = operation === 'service';
  const available = Object.keys(taxes).filter(t => service ? !['icms', 'ipi'].includes(t) : t !== 'iss');

  function prepare(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || draft) return;
    const data = new FormData(event.currentTarget);
    const read = (key: string) => String(data.get(key) ?? '').trim();
    const validFrom = read('validFrom');
    const validUntil = read('validUntil') || null;
    if (validUntil && validUntil <= validFrom) return warn('O fim deve ser posterior ao início.');
    if (prior && (validFrom <= prior.validFrom || (prior.validUntil && validFrom < prior.validUntil)))
      return warn('O início deve ser posterior ao início anterior e respeitar o fim da última versão.');
    const scenario = prior?.scenario ?? seed ?? {
      ...issuer, operation, destination: read('destination'), recipient: read('recipient'),
      classification: read('classification'), origin: service ? null : Number(read('origin')),
      cest: read('cest') || null, municipality: read('municipality') || null,
    };
    const cfop = read('cfop') || null;
    const prefix = issuer.state === scenario.destination ? '5' : '6';
    if (!service && !cfop?.startsWith(prefix)) return warn('Para este destino, o CFOP de venda deve começar com ' + prefix + '.');
    const components = available.filter(t => data.has(t)).map(tax => ({
      tax, code: read(tax + '-code'), taxClass: read(tax + '-class') || null,
      rate: percentage(read(tax + '-rate')), reduction: percentage(read(tax + '-reduction')),
      includeFreight: data.has(tax + '-freight'), includeOther: read(tax + '-other') === 'true',
    }));
    if (!components.length) return warn('Selecione pelo menos um tributo.');
    if (components.some(c => ![c.rate, c.reduction].every(n => Number.isFinite(n) && n <= 100)))
      return warn('Informe alíquotas e reduções de 0 a 100 com até seis casas decimais.');
    warn('');
    review({ scenario, validFrom, validUntil, reference: read('reference'), cfop, components });
  }

  return (
    <section className="space-y-3 rounded-xl border p-4">
      <h3 className="font-semibold">{previous ? 'Nova versão a partir da versão ' + previous.version : 'Novo cenário tributário'}</h3>
      {prior ? <p>{describe(prior.scenario)} · Início anterior em {date(prior.validFrom)}
        {prior.validUntil && ' · Fim exclusivo em ' + date(prior.validUntil)}</p>
        : seed ? <p>{describe(seed)}</p> : <p>Emitente · {regime(issuer.regime)} · {issuer.state}</p>}
      <form hidden={!!draft} onSubmit={prepare} className="space-y-4">
        <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
          {!prior && !seed && <>
            <label>Operação<select className={field} name="operation" value={operation} onChange={e => setOperation(e.target.value)}>
              <option value="sale">Venda</option><option value="service">Serviço</option>
            </select></label>
            <label>Destino<select className={field} name="destination" defaultValue={issuer.state}>
              {states.map(state => <option key={state}>{state}</option>)}
            </select></label>
            <label>Destinatário<select key={operation} className={field} name="recipient">
              {Object.entries(recipients).filter(([key]) => !service || key !== 'exempt').map(([key, label]) =>
                <option key={key} value={key}>{label}</option>)}
            </select></label>
            <label>{service ? 'Código de serviço' : 'NCM'}
              <input key={operation} className={field} name="classification" maxLength={service ? 32 : 8}
                pattern={service ? '.*\\S.*' : '[0-9]{8}'} required />
            </label>
            {service ? <label>Município (IBGE)<input className={field} name="municipality" pattern="[0-9]{7}" required /></label>
              : <>
                <label>Origem<input className={field} name="origin" pattern="[0-8]" required /></label>
                <label>CEST (opcional)<input className={field} name="cest" pattern="[0-9]{7}" /></label>
              </>}
          </>}
          {!service && <label>CFOP<input className={field} name="cfop" required pattern="[0-9]{4}" defaultValue={prior?.cfop ?? ''} /></label>}
          <label>Início<input className={field} name="validFrom" type="date" required defaultValue={start} /></label>
          <label>Fim exclusivo (opcional)<input className={field} name="validUntil" type="date" /></label>
          <label>Referência<input className={field} name="reference" required pattern=".*\S.*" maxLength={500} defaultValue={prior?.reference} /></label>
        </div>
        <div key={operation} className="space-y-2">
          {available.map(tax => <TaxFields key={tax} tax={tax} service={service} previous={prior?.components.find(c => c.tax === tax)} />)}
        </div>
        {warning && <p role="alert">{warning}</p>}
        <Button type="submit">Revisar regra</Button>
      </form>
      {draft && <>
        <p>{describe(draft.scenario)}</p>
        <p>Início em {date(draft.validFrom)} · {draft.validUntil ? 'Fim exclusivo em ' + date(draft.validUntil) : 'Sem fim definido'}</p>
        <Parameters policy={draft} />
        <p>A publicação é definitiva e afeta novas simulações. Cálculos gravados permanecem inalterados.</p>
        {prior?.validUntil && prior.validUntil < draft.validFrom && <p role="alert">Haverá um intervalo sem regra entre as versões.</p>}
        {error && <p role="alert">{error}</p>}
        <div className="flex flex-wrap gap-2">
          <Button disabled={busy} onClick={() => publish(draft)}>{busy ? 'Publicando…' : 'Confirmar publicação'}</Button>
          <Button variant="outline" disabled={busy} onClick={() => review(undefined)}>Voltar à edição</Button>
        </div>
      </>}
      <Button variant="outline" disabled={busy} onClick={cancel}>Cancelar</Button>
    </section>
  );
}
