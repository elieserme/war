import { useMutation } from '@tanstack/react-query';
import { useState } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { Button } from '@/components/ui/button';
import type { Catalog } from './tax-references';

type Preview = {
  catalog: Catalog; added: Catalog['entries']; changed: Catalog['entries']; missing: Catalog['entries'];
  productCount: number; products: { sku: string; name: string; ncm?: string; cest?: string }[];
};

export function ReferenceImport({ path, current, busy, confirm }: {
  path: string; current: Catalog; busy: boolean; confirm: (catalog: Catalog) => void;
}) {
  const [search, filter] = useState('');
  const preview = useMutation({
    mutationFn: ({ kind, file }: { kind: string; file?: File }) => {
      if (file && (!file.size || file.size > 12 * 1024 * 1024)) throw new RangeError();
      return api.post<Preview>(path + '/preview?kind=' + kind, file);
    },
    retry: false,
  });
  const data = preview.data;
  const error = preview.error;
  return (
    <details className="space-y-2 rounded border p-3">
      <summary className="cursor-pointer font-semibold">Atualizar tabelas de referência</summary>
      <fieldset disabled={busy || preview.isPending} className="space-y-2">
        <Button type="button" variant="outline" onClick={() => preview.mutate({ kind: 'siscomex' })}>Consultar NCM no Siscomex</Button>
        <p>Ou envie o JSON vigente do Siscomex ou um arquivo CEST revisado conforme os atos do CONFAZ. Limite de 12 MiB em UTF-8.</p>
        <a className="underline" download="modelo-cest.tsv" href={'data:text/tab-separated-values;charset=utf-8,' +
          encodeURIComponent('NCM\tCEST\tDescricao\tAto\tInicio\tFim\n')}>Baixar modelo CEST</a>
        <p>Use tabulações, um vínculo vigente por linha e datas em DD/MM/AAAA. Deixe Fim vazio se indeterminado.</p>
        {['ncm', 'cest'].map(kind => <label key={kind} className="block">
          {kind === 'ncm' ? 'NCM (.json)' : 'CEST (.tsv)'}
          <input type="file" className="block" accept={kind === 'ncm' ? '.json' : '.tsv,.txt'} onChange={event => {
            const file = event.target.files?.[0];
            event.target.value = '';
            if (file) preview.mutate({ kind, file });
          }} />
        </label>)}
        {preview.isPending && <p role="status">Comparando referências…</p>}
        {error && <p role="alert">{error instanceof RangeError || (error instanceof ApiError && error.status === 422)
          ? 'Confira o formato, o limite de tamanho, as vigências, as duplicidades e os conflitos com o cadastro.'
          : error instanceof ApiError && error.status === 502 ? 'Siscomex indisponível. Envie o JSON vigente.' : errorMessage(error)}</p>}
        {data && <>
          <p role="status">{data.added.length} inclusões · {data.changed.length} alterações · {data.missing.length} ausências</p>
          <p>Ausências serão mantidas. Confira possíveis revogações na fonte antes de encerrar vigências. Os produtos permanecem inalterados.</p>
          <label>Filtrar códigos da prévia<input type="search" value={search} onChange={e => filter(e.target.value)} /></label>
          {(['added', 'changed', 'missing'] as const).map((key, i) => <details key={key}>
            <summary>{['Inclusões', 'Alterações', 'Ausências'][i]} · até 50 por filtro</summary>
            {data[key].filter(x => x.ncm.includes(search) || x.cest?.includes(search)).slice(0, 50).map(x =>
              <p key={x.ncm + '/' + x.cest}>{x.ncm} {x.cest} · {x.description} · {x.source} · {x.from} a {x.until ?? 'sem término'}</p>)}
          </details>)}
          <details>
            <summary>{data.productCount} produtos para conferir (até 100 exibidos)</summary>
            {data.products.map((p, i) => <p key={i}>{p.sku} · {p.name} · {p.ncm} {p.cest}</p>)}
          </details>
          {current.revision !== data.catalog.revision
            ? <p role="alert">Reabra a consulta para carregar a revisão atual.</p>
            : <Button type="button" disabled={!data.added.length && !data.changed.length}
                onClick={() => confirm(data.catalog)}>Confirmar atualização</Button>}
          <Button type="button" variant="outline" onClick={() => preview.reset()}>Descartar prévia</Button>
        </>}
      </fieldset>
    </details>
  );
}
