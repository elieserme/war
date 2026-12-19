import { referenceProblems } from './reference-problems';
import { useState, type FormEvent } from 'react';
import { useMutation } from '@tanstack/react-query';
import { api, ApiError, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { field } from './tax-rule-view';

export type BatchProduct = {
  id: string; version: number; name: string; sku: string; ncm?: string | null; cest?: string | null; origin: number;
};
type Draft = { ncm: string; cest: string; origin: string };
export type ImportedProduct = BatchProduct & { classification: Change['classification'] };
type Change = { productId: string; classification: { productVersion: number; ncm: string; cest: string | null; origin: number } };

function values(p: BatchProduct): Draft {
  return { ncm: p.ncm ?? '', cest: p.cest ?? '', origin: String(p.origin) };
}
function problem(error: unknown, products: BatchProduct[]) {
  if (error instanceof ApiError) {
    if (error.status === 409) {
      const ids = 'productIds' in error.problem && Array.isArray(error.problem.productIds) ? error.problem.productIds : [];
      const names = products.filter(p => ids.includes(p.id)).map(p => p.sku);
      return 'Este envio não alterou o catálogo. Recarregue a seleção e confira os produtos modificados. ' + names.join(', ');
    }
    if (error.status === 404) return 'Há produto indisponível. Recarregue a seleção.';
    if (error.status === 422 && error.code && referenceProblems[error.code]) return referenceProblems[error.code];
    if (error.status === 422) return 'Confira os códigos e a origem de cada produto.';
  }
  return errorMessage(error) + ' Confira o histórico e a cobertura antes de repetir o envio.';
}

export function ClassificationBatch({ base, products, close, imported }: {
  imported?: ImportedProduct[];
  base: string;
  products: BatchProduct[];
  close: (message?: string, reset?: boolean) => void;
}) {
  const [drafts, setDrafts] = useState(() => imported?.map(p => values({ ...p, ...p.classification })) ?? products.map(values));
  const [changes, review] = useState<Change[]>(() => imported?.map(p => ({ productId: p.id, classification: p.classification })) ?? []);
  const [warning, warn] = useState('');
  const [cestMode, setCestMode] = useState('keep');
  const save = useMutation({
    mutationFn: (rows: Change[]) => api.post<{ updated: number; unchanged: number }>(base + '/tax/coverage/classifications', rows),
    retry: false,
    onSuccess: result => close('Lote concluído. Produtos alterados: ' + result.updated + '.', true),
  });
  function apply(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const read = (name: string) => String(data.get(name) ?? '').trim();
    if (!read('ncm') && !read('origin') && cestMode === 'keep') return warn('Escolha ao menos um campo para aplicar.');
    setDrafts(drafts.map(d => ({
      ncm: read('ncm') || d.ncm,
      origin: read('origin') || d.origin,
      cest: cestMode === 'keep' ? d.cest : cestMode === 'remove' ? '' : read('cest'),
    })));
    warn('');
  }
  function prepare() {
    const rows: Change[] = [];
    for (const [index, p] of products.entries()) {
      const d = drafts[index];
      const old = values(p);
      if (old.ncm === d.ncm && old.cest === d.cest && old.origin === d.origin) continue;
      if (!/^[0-9]{8}$/.test(d.ncm) || (d.cest && !/^[0-9]{7}$/.test(d.cest)) || !/^[0-8]$/.test(d.origin))
        return warn('Confira o produto ' + p.sku + '. Informe NCM com oito dígitos, CEST com sete quando aplicável e origem de 0 a 8.');
      rows.push({ productId: p.id, classification: {
        productVersion: p.version, ncm: d.ncm, cest: d.cest || null, origin: Number(d.origin),
      } });
    }
    if (!rows.length) return warn('Nenhum produto foi alterado.');
    warn('');
    review(rows);
  }
  function update(index: number, key: keyof Draft, value: string) {
    warn('');
    setDrafts(drafts.map((row, i) => i === index ? { ...row, [key]: value } : row));
  }
  const reviewing = changes.length > 0;
  const stale = save.error instanceof ApiError && [404, 409].includes(save.error.status);
  return (
    <section className="space-y-4 rounded-xl border p-4">
      <h3 className="font-semibold">Correção em lote · {products.length} selecionados</h3>
      <p>As mudanças valem para todas as lojas da empresa. Os cálculos já gravados serão preservados.</p>
      {!reviewing && <>
        <p>Preencha os campos comuns e aplique à seleção ou edite os produtos individualmente. Campos comuns em branco mantêm os valores da tabela.</p>
        <form onSubmit={apply} className="flex flex-wrap items-end gap-3">
          <label>NCM comum<input name="ncm" className={field} inputMode="numeric" pattern="[0-9]{8}" /></label>
          <label>Origem comum<input name="origin" className={field} inputMode="numeric" pattern="[0-8]" /></label>
          <label>CEST<select className={field} name="cestMode" value={cestMode} onChange={e => setCestMode(e.target.value)}>
            <option value="keep">Manter</option><option value="set">Substituir</option><option value="remove">Remover de todos</option>
          </select></label>
          {cestMode === 'set' && <label>CEST comum<input name="cest" className={field} required pattern="[0-9]{7}" inputMode="numeric" /></label>}
          <Button type="submit" variant="outline">Aplicar à tabela</Button>
        </form>
      </>}
      {reviewing && <p role="status">Alterações em {changes.length} de {products.length} produtos. Confira os valores anteriores e novos antes de confirmar.</p>}
      <div className="max-h-96 overflow-auto rounded-lg border">
        <table className="w-full text-left tabular-nums [&_th]:p-2 [&_td]:p-2">
          <thead className="sticky top-0 bg-muted"><tr><th>Produto</th><th>NCM</th><th>CEST</th><th>Origem</th></tr></thead>
          <tbody className="divide-y">{products.map((p, i) => {
            if (reviewing && !changes.some(x => x.productId === p.id)) return null;
            const old = values(p);
            return (
              <tr key={p.id}>
                <th scope="row">{p.name} · {p.sku}</th>
                {(['ncm', 'cest', 'origin'] as const).map(key => {
                  const current = drafts[i][key];
                  const changed = old[key] !== current;
                  return (
                    <td key={key} className="whitespace-nowrap">
                      {changed && <div className="text-muted-foreground">Antes · {old[key] || '—'}</div>}
                      {reviewing ? <span className={changed ? 'font-semibold' : ''}>{current || (changed ? 'Remover' : '—')}</span> :
                        <div className="flex items-center gap-2">
                          <input aria-label={key + ' ' + p.sku} className="w-28 rounded border p-2" inputMode="numeric"
                            value={current} onChange={e => update(i, key, e.target.value)} />
                          {key === 'cest' && current && <Button variant="outline" onClick={() => update(i, key, '')}>Remover</Button>}
                        </div>}
                    </td>
                  );
                })}
              </tr>
            );
          })}</tbody>
        </table>
      </div>
      {warning && <p role="alert">{warning}</p>}
      {save.error && <p role="alert">{problem(save.error, products)}</p>}
      <div className="flex flex-wrap gap-2">
        {reviewing ? <>
          <Button disabled={save.isPending || stale} onClick={() => save.mutate(changes)}>
            {save.isPending ? 'Salvando…' : 'Confirmar lote'}
          </Button>
          {!stale && <Button variant="outline" disabled={save.isPending} onClick={() => { review([]); save.reset(); }}>Voltar à edição</Button>}
        </> : <Button onClick={prepare}>Revisar lote</Button>}
        <Button variant="outline" disabled={save.isPending} onClick={() => close(undefined, stale)}>
          {stale ? 'Recarregar e refazer seleção' : 'Cancelar lote'}
        </Button>
      </div>
    </section>
  );
}
