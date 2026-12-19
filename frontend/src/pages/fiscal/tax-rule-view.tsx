export type Issuer = { state: string; regime: string };
export type Scenario = Issuer & {
  destination: string;
  recipient: string;
  operation: string;
  classification: string;
  origin: number | null;
  cest: string | null;
  municipality: string | null;
};
export type Component = {
  tax: string;
  code: string;
  taxClass: string | null;
  rate: number;
  reduction: number;
  includeFreight: boolean;
  includeOther?: boolean | null;
};
export type Policy = {
  scenario: Scenario;
  validFrom: string;
  validUntil: string | null;
  reference: string;
  cfop: string | null;
  components: Component[];
};
export type Rule = { id: string; version: number; policy: Policy };

export const taxes: Record<string, string> = {
  icms: 'ICMS', ipi: 'IPI', pis: 'PIS', cofins: 'COFINS', iss: 'ISS',
  ibs_state: 'IBS estadual', ibs_city: 'IBS municipal', cbs: 'CBS',
};
export const recipients: Record<string, string> = {
  consumer: 'Consumidor', taxpayer: 'Contribuinte', exempt: 'Contribuinte isento',
};
export const regime = (id: string) => id === 'mei' ? 'MEI' : id === 'simples_nacional' ? 'Simples Nacional' : id;
export const date = (day: string) => day.split('-').reverse().join('/');
export const field = 'block mt-1 w-full rounded-md border p-2 bg-background';

export function describe(s: Scenario) {
  const item = s.operation === 'sale'
    ? 'NCM ' + s.classification + ' · Origem ' + s.origin + (s.cest ? ' · CEST ' + s.cest : '')
    : 'Serviço ' + s.classification + ' · Município ' + s.municipality;
  return [item, regime(s.regime), s.state + ' → ' + s.destination, recipients[s.recipient]].join(' · ');
}

export function groupRules(rules: Rule[]) {
  const groups = new Map<string, Rule[]>();
  for (const rule of rules) {
    const s = rule.policy.scenario;
    const key = JSON.stringify([s.regime, s.state, s.destination, s.operation, s.recipient,
      s.classification, s.origin, s.cest, s.municipality]);
    const group = groups.get(key) ?? [];
    group.push(rule);
    groups.set(key, group);
  }
  return Array.from(groups.values(), list => list.sort((a, b) => b.version - a.version));
}

export function period(policy: Policy, today: string, successor?: string) {
  const end = policy.validUntil ?? successor;
  const status = today < policy.validFrom ? 'Futura' : end && today >= end ? 'Encerrada' : 'Vigente';
  return status + ' · ' + date(policy.validFrom) + (end ? ' até ' + date(end) + ' (exclusivo)' : ' em diante');
}

const pct = (value: number) => value.toLocaleString('pt-BR', { maximumFractionDigits: 6 }) + '%';
export function Parameters({ policy }: { policy: Policy }) {
  return (
    <div className="space-y-2">
      <p className="break-words">{policy.reference}{policy.cfop && ' · CFOP ' + policy.cfop}</p>
      <div className="overflow-x-auto">
        <table className="w-full text-left whitespace-nowrap tabular-nums [&_td]:p-2 [&_th]:p-2">
          <thead className="bg-muted"><tr>
            <th>Tributo</th><th>Código</th><th>Classe</th><th>Alíquota</th><th>Redução</th><th>Frete</th><th>Outras despesas</th>
          </tr></thead>
          <tbody>{policy.components.map(c => (
            <tr key={c.tax}>
              <th scope="row">{taxes[c.tax]}</th><td>{c.code}</td><td>{c.taxClass ?? '—'}</td>
              <td>{pct(c.rate)}</td><td>{pct(c.reduction)}</td><td>{c.includeFreight ? 'Sim' : 'Não'}</td>
              <td>{c.includeOther == null ? 'Sem definição' : c.includeOther ? 'Sim' : 'Não'}</td>
            </tr>
          ))}</tbody>
        </table>
      </div>
    </div>
  );
}
