import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { RuleEditor } from './tax-rule-editor';
import { describe, field, groupRules, Parameters, period, taxes } from './tax-rule-view';
import type { Issuer, Policy, Rule } from './tax-rule-view';

function problem(error: unknown) {
  if (error instanceof ApiError) {
    if (error.code === 'stale_tax_rule')
      return 'Já existe outra versão. Cancele a edição e confira a versão mais recente antes de publicar.';
    if (error.code === 'tax_period_conflict')
      return 'As datas conflitam com uma versão publicada. Confira o início e o fim exclusivo.';
    if (error.code === 'invalid_tax_rule')
      return 'Verifique o perfil do emitente, a classificação, os códigos e os percentuais.';
  }
  return errorMessage(error);
}

type Props = { base: string; scope: string; issuer?: Issuer; manage: boolean };

export function TaxRules({ base, scope, issuer, manage }: Props) {
  const [editor, edit] = useState<{ previous?: Rule }>();
  const [filter, setFilter] = useState('');
  const [notice, notify] = useState('');
  const cache = useQueryClient();
  const path = base + '/tax/rules';
  const key = ['fiscal-next', scope, 'tax-rules'];
  const query = useQuery({ queryKey: key, queryFn: () => api.get<Rule[]>(path), retry: false });
  const save = useMutation({
    mutationFn: (policy: Policy) => api.post<Rule>(path + '?expectedVersion=' + (editor?.previous?.version ?? 0), policy),
    retry: false,
    onSuccess: rule => {
      edit(undefined);
      setFilter('');
      notify('Versão ' + rule.version + ' publicada. ' + describe(rule.policy.scenario));
      return cache.invalidateQueries({ queryKey: key });
    },
    onError: () => cache.invalidateQueries({ queryKey: key }),
  });
  function open(previous?: Rule) {
    save.reset();
    notify('');
    edit({ previous });
  }
  const today = new Date().toLocaleDateString('sv-SE', { timeZone: 'America/Sao_Paulo' });
  const search = filter.trim().toLocaleLowerCase('pt-BR');
  const groups = groupRules(query.data ?? []).filter(list => list.some(({ policy: p }) =>
    [describe(p.scenario), p.reference, p.cfop, ...p.components.map(c => taxes[c.tax])]
      .join(' ').toLocaleLowerCase('pt-BR').includes(search)));
  return (
    <section className="space-y-4 text-sm">
      <h2 className="text-base font-semibold">Regras tributárias</h2>
      <p>Parâmetros de simulação interna. As datas finais indicam o primeiro dia sem cobertura da versão.</p>
      {notice && <p role="status">{notice}</p>}
      {editor && manage && issuer ?
        <RuleEditor issuer={issuer} previous={editor.previous} busy={save.isPending}
          error={save.error ? problem(save.error) : ''} cancel={() => edit(undefined)}
          publish={policy => save.mutate(policy)} />
        : <>
          <div className="flex flex-wrap items-end gap-3">
            <label className="min-w-0 flex-1">Buscar cenário
              <input className={field} value={filter} onChange={e => setFilter(e.target.value)}
                placeholder="Classificação, referência, CFOP ou tributo" />
            </label>
            {manage && issuer && query.isSuccess &&
              <Button onClick={() => open()}>Novo cenário</Button>}
          </div>
          {manage && !issuer && <p>É preciso carregar o cadastro do emitente para publicar regras.</p>}
          {query.isPending && <p>Consultando regras…</p>}
          {query.error && <p role="alert">{errorMessage(query.error)}</p>}
          {query.isSuccess && !groups.length && <p>{search ? 'Nenhum cenário corresponde à busca.' : 'Nenhuma regra publicada.'}</p>}
          {groups.map(list => {
            const latest = list[0];
            const scenario = latest.policy.scenario;
            return (
              <article key={latest.id} className="space-y-3 rounded-xl border p-4">
                <header className="flex flex-wrap items-center justify-between gap-2">
                  <h3 className="font-medium">{describe(scenario)}</h3>
                  {manage && issuer?.regime === scenario.regime && issuer.state === scenario.state &&
                    <Button variant="outline" onClick={() => open(latest)}>Nova versão</Button>}
                </header>
                {list.map((rule, i) => (
                  <details key={rule.id} className="border-t pt-2">
                    <summary className="cursor-pointer">
                      Versão {rule.version} · {period(rule.policy, today, list[i - 1]?.policy.validFrom)}
                      {' · '}{rule.policy.components.map(c => taxes[c.tax]).join(', ')}
                    </summary>
                    <Parameters policy={rule.policy} />
                  </details>
                ))}
              </article>
            );
          })}
        </>}
    </section>
  );
}
