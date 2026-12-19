type Component = {
  tax: string;
  code: string;
  taxClass?: string;
  rate: number;
  basis: number;
  deduction: number;
  amount: number;
};
type Rule = {
  version: number;
  policy: {
    reference: string;
    validFrom: string;
    validUntil?: string;
    cfop?: string;
    scenario: { regime: string; state: string; classification: string };
    components: { tax: string; reduction: number; includeFreight: boolean; includeOther?: boolean }[];
  };
};
const statuses = { added: 'Incluído', removed: 'Removido', changed: 'Alterado', unchanged: 'Sem alteração' };
type Change = {
  tax: string;
  before: Component | null;
  after: Component | null;
  status: keyof typeof statuses;
  basisDelta: number | null;
  amountDelta: number | null;
};
export type TaxReport = { input: { competence: string } } & (
  | { compareTo: string; beforeRule: Rule; afterRule: Rule; changes: Change[] }
  | { rule: Rule; components: Component[] }
);

const names: Record<string, string> = { ibs_state: 'IBS estadual', ibs_city: 'IBS municipal' };
const name = (key: string) => names[key] ?? key.toUpperCase();
const money = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' });
const percent = (n: number) => n.toLocaleString('pt-BR', { maximumFractionDigits: 6 }) + '%';
const date = (day: string) => day.split('-').reverse().join('/');

function Policy({ rule, day }: { rule: Rule; day: string }) {
  const { policy: p, version } = rule;
  return (
    <details className="min-w-0 rounded-lg border p-3 text-sm">
      <summary className="cursor-pointer font-medium">Regra aplicada em {date(day)} · Versão {version}</summary>
      <p className="mt-2 break-words">{p.reference}</p>
      <p>{p.scenario.regime === 'mei' ? 'MEI' : 'Simples Nacional'} · {p.scenario.state} · Classificação {p.scenario.classification}
        {p.cfop && ' · CFOP ' + p.cfop}</p>
      <p>Início em {date(p.validFrom)} · {p.validUntil ? 'Fim exclusivo em ' + date(p.validUntil) : 'Sem fim explícito'}</p>
      {p.components.map(c => (
        <p key={c.tax} className="mt-2">
          {name(c.tax)} · Redução {percent(c.reduction)} · {c.includeFreight ? 'Com frete' : 'Sem frete'} · {' '}
          {c.includeOther == null ? 'Outras despesas sem definição' : c.includeOther ? 'Com outras despesas' : 'Sem outras despesas'}
        </p>
      ))}
    </details>
  );
}

function Values({ item }: { item: Component | null }) {
  if (!item) return <td className="p-3 text-muted-foreground">Ausente na regra</td>;
  return (
    <td className="p-3">
      <strong>{money.format(item.amount)}</strong> · {percent(item.rate)}
      <div>Base {money.format(item.basis)}</div>
      <div>Dedução {money.format(item.deduction)}</div>
      <div>Código {item.code}{item.taxClass && ' · Classe ' + item.taxClass}</div>
    </td>
  );
}

export function TaxResults({ report }: { report: TaxReport }) {
  const day = report.input.competence;
  const comparison = 'compareTo' in report ? report : null;
  return (
    <section className="space-y-3" aria-live="polite">
      <h3 className="font-semibold">{comparison ? 'Comparação por tributo' : 'Resultado por tributo'}</h3>
      <div className="overflow-x-auto rounded-lg border">
        <table className="w-full text-left text-sm whitespace-nowrap tabular-nums">
          <thead className="bg-muted">
            <tr>
              <th className="p-3">Tributo</th>
              <th className="p-3">{date(day)}</th>
              {comparison && <><th className="p-3">{date(comparison.compareTo)}</th><th className="p-3">Diferença</th></>}
            </tr>
          </thead>
          <tbody className="divide-y">
            {'changes' in report ? report.changes.map(c => (
              <tr key={c.tax}>
                <th scope="row" className="p-3">{name(c.tax)}</th>
                <Values item={c.before} />
                <Values item={c.after} />
                <td className="p-3">
                  <strong>{statuses[c.status]}</strong>
                  {c.amountDelta != null && <div>Valor {money.format(c.amountDelta)}</div>}
                  {c.basisDelta != null && <div>Base {money.format(c.basisDelta)}</div>}
                </td>
              </tr>
            )) : report.components.map(c => (
              <tr key={c.tax}>
                <th scope="row" className="p-3">{name(c.tax)}</th>
                <Values item={c} />
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {comparison && <p className="text-sm">Diferença entre a segunda e a primeira data. Tributos ausentes em uma regra ficam sem diferença calculada.</p>}
      <div className="grid gap-2 md:grid-cols-2">
        <Policy rule={'rule' in report ? report.rule : report.beforeRule} day={day} />
        {comparison && <Policy rule={comparison.afterRule} day={comparison.compareTo} />}
      </div>
    </section>
  );
}
