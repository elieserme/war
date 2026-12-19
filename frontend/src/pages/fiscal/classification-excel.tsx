import { referenceProblems } from './reference-problems';
import { useMutation } from '@tanstack/react-query';
import { api, ApiError, errorMessage, rawRequest } from '@/api/client';
import { Button } from '@/components/ui/button';
import type { BatchProduct, ImportedProduct } from './classification-batch';

const reasons = {
  ...referenceProblems,
  cell: 'Use apenas valores, sem fórmulas.',
  product: 'Confira a loja e o produto.',
  duplicate: 'Produto repetido.',
  stale: 'Dados originais alterados. Exporte novamente.',
  classification: 'Confira NCM (8 dígitos), CEST (7 dígitos ou REMOVER) e origem (0 a 8).',
};
type Preview = { referenceValidation?: boolean; errors: { line: number; code: keyof typeof reasons }[]; changes: ImportedProduct[]; unchanged: number };

export function ClassificationExcel({ base, products, review }: {
  base: string; products: BatchProduct[]; review: (rows: ImportedProduct[]) => void;
}) {
  const path = base + '/tax/coverage/excel/';
  const download = useMutation({
    mutationFn: async () => {
      const response = await rawRequest(path + 'export', { method: 'POST', body: products.map(p => p.id) });
      const link = document.createElement('a');
      link.href = URL.createObjectURL(await response.blob());
      link.download = 'classificacoes.xlsx';
      link.click();
      setTimeout(() => URL.revokeObjectURL(link.href), 1000);
    },
  });
  const preview = useMutation({
    mutationFn: (file: File) => {
      if (!file.size || file.size > 1048576 || !/\.xlsx$/i.test(file.name)) throw new RangeError();
      return api.post<Preview>(path + 'preview', file);
    },
    retry: false,
  });
  const result = preview.data;
  const error = preview.error;
  return (
    <details className="space-y-3 rounded-xl border p-4">
      <summary className="cursor-pointer font-semibold">Classificações por Excel</summary>
      <p>Selecione até 100 produtos para exportar. Edite somente Novo NCM, Novo CEST e Nova origem.
        Mantenha o formato de texto. Deixe em branco para manter ou digite REMOVER para apagar o CEST.</p>
      <Button type="button" variant="outline" disabled={!products.length || download.isPending}
        onClick={() => download.mutate()}>Exportar seleção (.xlsx)</Button>
      {download.error && <p role="alert">{errorMessage(download.error)}</p>}
      <label className="block">Validar planilha (.xlsx, até 1 MB)
        <input className="block" type="file" accept=".xlsx" disabled={preview.isPending} onChange={event => {
          const file = event.target.files?.[0];
          event.target.value = '';
          if (file) preview.mutate(file);
        }} />
      </label>
      {preview.isPending && <p role="status">Validando planilha…</p>}
      {error && <p role="alert">{error instanceof RangeError || (error instanceof ApiError && error.status === 422)
        ? 'Confira o modelo exportado, o limite de 100 produtos e o tamanho do arquivo.' : errorMessage(error)}</p>}
      {result?.referenceValidation === false && <p>Validação pelas referências da loja desativada. Confira os códigos antes de confirmar.</p>}
      {result && (result.errors.length ? <ul role="alert">
        {result.errors.map(e => <li key={e.line}>Linha {e.line} · {reasons[e.code]}</li>)}
      </ul> : <>
        <p role="status">{preview.variables?.name} · {result.changes.length} com alterações e {result.unchanged} sem alterações.
          A planilha define o lote, independentemente da seleção atual. Nenhuma alteração foi salva.</p>
        {!!result.changes.length && <Button type="button" onClick={() => review(result.changes)}>Revisar planilha</Button>}
      </>)}
    </details>
  );
}
