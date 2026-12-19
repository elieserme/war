import { ReferenceHistory } from './reference-history';
import { ReferenceImport } from './reference-import';
import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import { field } from './tax-rule-view';

type Entry = { ncm: string; cest: string | null; description: string; source: string; from: string; until: string | null };
export type Catalog = { revision: number; enforce: boolean; entries: Entry[] };
type Props = { base: string; manage: boolean; scope: string; today: string };

export function TaxReferences({ base, manage, scope, today }: Props) {
  const [open, show] = useState(false);
  const [search, filter] = useState('');
  const [editing, edit] = useState<number>();
  const cache = useQueryClient();
  const queryKey = ['fiscal-next', scope, 'references'];
  const path = base + '/tax/references';
  const query = useQuery({ queryKey, queryFn: () => api.get<Catalog>(path), staleTime: 30_000, enabled: open && editing === undefined });
  const save = useMutation({
    mutationFn: (catalog: Catalog) => api.post<Catalog>(path, catalog),
    retry: false,
    onSuccess: catalog => {
      cache.setQueryData(queryKey, catalog);
      edit(undefined);
    },
  });
  const data = query.data;
  const current = editing === undefined ? undefined : data?.entries[editing];
  const matches = data?.entries.map((row, index) => ({ row, index })).filter(({ row }) =>
    [row.ncm, row.cest, row.description, row.source].some(value => value?.toLowerCase().includes(search.trim().toLowerCase())));
  const error = save.error;
  return (
    <section className="space-y-3 rounded-xl border p-4">
      <Button variant="outline" type="button" aria-expanded={open} onClick={() => {
        if (open && editing === undefined) void cache.invalidateQueries({ queryKey, refetchType: 'none' });
        show(!open);
      }}>Referências NCM e CEST</Button>
      {open && <>
        <p>Confira a descrição e o segmento na fonte oficial. O vínculo por código não determina sozinho o enquadramento fiscal.</p>
        {query.isLoading && <p>Carregando referências…</p>}
        {query.error && <p role="alert">{errorMessage(query.error)}</p>}
        {data && <>
          <p role="status">Revisão {data.revision} · {data.entries.length} referências · Validação {data.enforce ? 'obrigatória' : 'desativada'}</p>
          <ReferenceHistory scope={scope} path={path} revision={data.revision} />
          {manage && editing === undefined && <ReferenceImport key={data.revision} path={path} current={data}
            busy={save.isPending} confirm={catalog => save.mutate(catalog)} />}
          {manage && <fieldset disabled={save.isPending} className="space-y-3">
            <p>Ative após cadastrar os códigos usados pela loja. Códigos ausentes ou fora de vigência bloquearão correções e importações.</p>
            <Button type="button" variant="outline" disabled={editing !== undefined || (!data.enforce && !data.entries.some(e => !e.cest))}
              onClick={() => save.mutate({ ...data, enforce: !data.enforce })}>
              {data.enforce ? 'Desativar validação' : 'Ativar validação'}
            </Button>
            {editing === undefined
              ? <Button type="button" onClick={() => { save.reset(); edit(-1); }}>Nova referência</Button>
              : <form key={data.revision + '/' + editing} className="grid gap-2 sm:grid-cols-2" onSubmit={event => {
                event.preventDefault();
                const form = new FormData(event.currentTarget);
                const read = (name: string) => String(form.get(name) ?? '').trim();
                const entry = { ncm: read('refNcm'), cest: read('refCest') || null, description: read('description'),
                  source: read('source'), from: read('refFrom'), until: read('refUntil') || null };
                const entries = [...data.entries];
                entries[editing < 0 ? entries.length : editing] = entry;
                save.mutate({ ...data, entries });
              }}>
                <label>NCM completo ou prefixo para CEST<input required className={field} name="refNcm" pattern="[0-9]{2}|[0-9]{4,8}" defaultValue={current?.ncm} /></label>
                <label>CEST (vazio para cadastrar NCM de 8 dígitos)<input className={field} name="refCest" pattern="[0-9]{7}" defaultValue={current?.cest ?? ''} /></label>
                <label>Descrição e segmento<input required className={field} name="description" maxLength={4096} defaultValue={current?.description} /></label>
                <label>Fonte oficial e versão ou ato<input required className={field} name="source" maxLength={250} defaultValue={current?.source} /></label>
                <label>Início da vigência<input required className={field} type="date" name="refFrom" defaultValue={current?.from ?? today} /></label>
                <label>Último dia de vigência<input className={field} type="date" name="refUntil" defaultValue={current?.until ?? ''} /></label>
                <Button type="submit">Salvar referência</Button>
                <Button type="button" variant="outline" onClick={() => { edit(undefined); save.reset(); }}>Cancelar</Button>
              </form>}
          </fieldset>}
          {error && <p role="alert">{error instanceof ApiError && error.status === 409
            ? 'Cadastro alterado por outra pessoa. Reabra a tela para consultar a revisão atual.'
            : error instanceof ApiError && error.status === 422
              ? 'Confira os códigos, a fonte e as datas. Vigências do mesmo vínculo não podem se sobrepor.'
              : errorMessage(error)}</p>}
          <label>Pesquisar referências<input className={field} type="search" value={search} onChange={e => filter(e.target.value)} /></label>
          <p>{matches?.length} resultados. Exibindo até 50.</p>
          <ul className="divide-y">{matches?.slice(0, 50).map(({ row, index }) => (
            <li key={index} className="py-2">
              <strong>{row.ncm} {row.cest && '· CEST ' + row.cest}</strong> · {row.description}
              <p>{row.source} · {row.from} até {row.until ?? 'sem término'} · {today < row.from ? 'Futura' : row.until && today > row.until ? 'Vencida' : 'Vigente'}</p>
              {manage && editing === undefined && <Button type="button" variant="outline" disabled={save.isPending}
                onClick={() => { save.reset(); edit(index); }}>Editar referência</Button>}
            </li>
          ))}</ul>
        </>}
      </>}
    </section>
  );
}
