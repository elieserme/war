import { referenceProblems } from './reference-problems';
import { useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import { api, ApiError, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { field, type Rule, type Scenario } from './tax-rule-view';
import { RuleEditor } from './tax-rule-editor';

type Classification = { ncm: string; origin: number; cest: string | null };
export type Correction = {
  item: { id: string; name: string; sku: string; version: number; origin: number; ncm?: string; cest?: string };
  rule?: { seed: Scenario; start: string; previous?: Rule };
};

function problem(error: unknown) {
  if (error instanceof ApiError) {
    if (error.status === 409) return 'O produto ou a regra mudou, ou o período conflita com outra versão. Volte ao diagnóstico e confira os dados atualizados.';
    if (error.status === 422 && error.code && referenceProblems[error.code]) return referenceProblems[error.code];
    if (error.status === 422) return 'Confira os códigos, a classificação e os parâmetros informados.';
  }
  return errorMessage(error);
}

export function CoverageCorrection({ base, correction, close }: {
  base: string;
  correction: Correction;
  close: (message?: string) => void;
}) {
  const { item, rule } = correction;
  const [draft, review] = useState<Classification>();
  const save = useMutation({
    retry: false,
    mutationFn: (data: object) => api.post(base + '/tax/coverage/' + item.id + (rule ? '/rules' : '/classification'),
      { ...data, productVersion: item.version }),
    onSuccess: () => close(rule ? 'Regra publicada.' : 'Classificação atualizada.'),
  });
  const error = save.error ? problem(save.error) : '';
  return (
    <section className="space-y-3 rounded-xl border p-4">
      <h3 className="font-semibold">{item.name} · {item.sku}</h3>
      {rule ? <>
        <p>Esta regra vale para todos os produtos com o mesmo cenário neste estabelecimento. Confira os parâmetros antes de publicar.</p>
        <RuleEditor issuer={rule.seed} seed={rule.seed} previous={rule.previous} start={rule.start}
          busy={save.isPending} error={error} cancel={() => close()}
          publish={policy => save.mutate({ policy, expectedVersion: rule.previous?.version ?? 0 })} />
      </> : <>
        <p>A classificação será alterada em todas as lojas da empresa. Cálculos já gravados serão preservados.</p>
        <p>Cadastro atual · NCM {item.ncm || '—'} · CEST {item.cest || '—'} · Origem {item.origin}</p>
        <form hidden={!!draft} onSubmit={event => {
          event.preventDefault();
          const data = new FormData(event.currentTarget);
          review({ ncm: String(data.get('ncm')), cest: String(data.get('cest')) || null, origin: Number(data.get('origin')) });
        }}>
          <div className="mb-3 grid gap-3 sm:grid-cols-3">
            <label>NCM<input className={field} name="ncm" inputMode="numeric" required pattern="[0-9]{8}" defaultValue={item.ncm ?? ''} /></label>
            <label>CEST (opcional)<input className={field} name="cest" inputMode="numeric" pattern="[0-9]{7}" defaultValue={item.cest ?? ''} /></label>
            <label>Origem<input className={field} name="origin" inputMode="numeric" required pattern="[0-8]" defaultValue={item.origin} /></label>
          </div>
          <Button type="submit">Revisar classificação</Button>
        </form>
        {draft && <>
          <p>Novo cadastro · NCM {draft.ncm} · CEST {draft.cest || '—'} · Origem {draft.origin}</p>
          {error && <p role="alert">{error}</p>}
          <div className="flex flex-wrap gap-2">
            <Button disabled={save.isPending || (draft.ncm === item.ncm && draft.cest === (item.cest ?? null) && draft.origin === item.origin)}
              onClick={() => save.mutate(draft)}>Confirmar alteração</Button>
            <Button variant="outline" disabled={save.isPending} onClick={() => review(undefined)}>Editar</Button>
          </div>
        </>}
        <Button variant="outline" disabled={save.isPending} onClick={() => close()}>Voltar ao diagnóstico</Button>
      </>}
    </section>
  );
}
