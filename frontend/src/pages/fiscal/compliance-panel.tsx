export const levels = { regular: 'Regulares', attention: 'Atenção', critical: 'Críticos' };
export const referenceLabels = {
  ncm_expired: 'NCM vencido', cest_expired: 'Vínculo CEST vencido',
  ncm_unmatched: 'NCM sem referência vigente', cest_unmatched: 'CEST sem vínculo vigente com o NCM',
};
export type Compliance = {
  severity: Record<keyof typeof levels, number>;
  referenceIssues: number; referenceExpired: number; enforce: boolean;
  evolution: { at: string; productCount: number; revision: number }[];
};

export function CompliancePanel({ data, total, day, current, choose }: {
  data: Compliance; total: number; day: string; current?: string; choose: (status: string) => void;
}) {
  const { severity, evolution } = data;
  const max = Math.max(1, ...evolution.map(x => x.productCount));
  const percent = new Intl.NumberFormat('pt-BR', { style: 'percent', maximumFractionDigits: 1 });
  return (
    <section className="space-y-3 rounded-xl border p-4" aria-label="Painel de conformidade">
      <h3 className="font-semibold">Conformidade tributária · {total} produtos</h3>
      <p className="text-sm">{data.enforce
        ? 'As referências NCM e CEST são avaliadas em ' + day + '.'
        : 'Validação de referências desativada. Os indicadores consideram o cadastro e a cobertura das regras.'}
        {' '}Selecione um indicador para filtrar todo o catálogo e limpar a busca. A seleção de produtos será mantida.</p>
      <div className="grid gap-3 sm:grid-cols-3">
        {([
          ['critical', 'Pendência de cadastro, regra ou referência', 'border-red-500'],
          ['attention', 'Cobertura termina nos 30 dias seguintes', 'border-amber-500'],
          ['regular', 'Sem pendências ou vencimento próximo de regra', 'border-emerald-500'],
        ] as const).map(([key, hint, color]) => (
          <button type="button" key={key} aria-pressed={current === key} onClick={() => choose(key)}
            className={'rounded-lg border border-l-4 p-3 text-left hover:bg-muted aria-pressed:bg-muted ' + color}>
            {levels[key]}
            <strong className="block text-2xl">{severity[key]} · {percent.format(severity[key] / total)}</strong>
            <span className="text-sm">{hint}</span>
          </button>
        ))}
      </div>
      {data.enforce && <div className="flex flex-wrap gap-4 text-sm">
        <button type="button" className="underline" onClick={() => choose('reference_issue')}>
          Pendências de referência · {data.referenceIssues}
        </button>
        <button type="button" className="underline" onClick={() => choose('reference_expired')}>
          Referências vencidas · {data.referenceExpired}
        </button>
      </div>}
      <h4 className="font-medium">Produtos afetados por mudanças de referências</h4>
      {evolution.length ? <>
        <p className="text-sm">Últimas verificações concluídas pelo monitor, independentemente do período consultado.</p>
        <ol>{evolution.map(point => (
          <li className="flex items-center gap-3 text-sm" key={point.at}>
            <time dateTime={point.at}>{new Date(point.at).toLocaleDateString('pt-BR', { timeZone: 'America/Sao_Paulo' })}</time>
            <span className="flex-1 rounded bg-muted" aria-hidden="true">
              <span className="block h-2 rounded bg-primary" style={{ width: (100 * point.productCount / max) + '%' }} />
            </span>
            <strong>{point.productCount}</strong>
          </li>
        ))}</ol>
      </> : <p className="text-sm">O monitor ainda não concluiu uma verificação de referências.</p>}
    </section>
  );
}
