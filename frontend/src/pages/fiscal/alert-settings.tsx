import { useState, type FormEvent } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';

type WindowRule = { scope: 'product' | 'category'; id: string; days: number };
type Option = Omit<WindowRule, 'days'> & { label: string };

function ExpiryRules({ path, scope, rows, labels, change }: {
  path: string; scope: string; rows: WindowRule[]; labels: Record<string, string>; change: (rows: WindowRule[]) => void;
}) {
  const [term, search] = useState('');
  const [names, setNames] = useState<Record<string, string>>({});
  const options = useQuery({
    queryKey: ['fiscal-next', scope, 'stock-expiry-options', term],
    queryFn: ({ signal }) => api.get<{ products: Option[]; categories: Option[] }>(path + '/expiry-options', { term }, { signal }),
  });
  const list = [...(options.data?.categories ?? []), ...(options.data?.products ?? [])];
  return (
    <fieldset className="space-y-3 rounded-lg border p-4">
      <legend>Validade do estoque</legend>
      <p>O aviso inclui lotes e séries com saldo no estabelecimento. O prazo padrão é de 30 dias.
        O produto tem prioridade sobre a categoria direta. Use zero para alertar a partir do vencimento.</p>
      <input className="w-full rounded border p-2" type="search" aria-label="Pesquisar produto ou categoria"
        placeholder="Nome ou SKU" maxLength={100} value={term} onChange={e => search(e.target.value)} />
      {options.error && <p role="alert">{errorMessage(options.error)}</p>}
      <select aria-label="Adicionar prazo" className="w-full rounded border p-2" value="" disabled={rows.length >= 200}
        onChange={e => {
          const option = list.find(x => x.scope + '/' + x.id === e.target.value);
          if (!option) return;
          setNames({ ...names, [option.id]: option.label });
          change([...rows, { scope: option.scope, id: option.id, days: 30 }]);
        }}>
        <option value="">Adicionar prazo · até 50 resultados por tipo</option>
        {list.map(x => <option key={x.scope + x.id} value={x.scope + '/' + x.id}
          disabled={rows.some(r => r.id === x.id && r.scope === x.scope)}>
          {x.scope === 'product' ? 'Produto' : 'Categoria'} · {x.label}
        </option>)}
      </select>
      {rows.map((r, index) => <div key={r.scope + r.id} className="flex flex-wrap items-center gap-2">
        <label>{r.scope === 'product' ? 'Produto' : 'Categoria'} · {names[r.id] ?? labels[r.id] ?? r.id}
          <input className="mx-2 w-20 rounded border p-2" type="number" min={0} max={365} required
            value={Number.isNaN(r.days) ? '' : r.days} onChange={e => change(rows.map((x, i) =>
              i === index ? { ...x, days: e.target.valueAsNumber } : x))} /> dias</label>
        <Button type="button" variant="outline" onClick={() => change(rows.filter((_, i) => i !== index))}>Remover prazo</Button>
      </div>)}
    </fieldset>
  );
}

type Policy = {
  expiryWindows?: WindowRule[] | null;
  revision: number;
  enabled: boolean;
  recipients: string[];
  minimumPriority: string;
  startMinute: number;
  endMinute: number;
  categories: string[];
};
type Settings = {
  labels?: Record<string, string>;
  policy: Policy;
  allowed: string[];
  rules: { key: string; label: string; critical: boolean }[];
};
function time(value: number) {
  return [Math.floor(value / 60), value % 60]
    .map((n) => String(n).padStart(2, '0'))
    .join(':');
}
function minutes(value: string) {
  const [hour, minute] = value.split(':').map(Number);
  return hour * 60 + minute;
}
function problem(e: unknown) {
  if (e instanceof ApiError) {
    if (e.code === 'alert_target_unavailable')
      return 'Configure as caixas autorizadas para este estabelecimento na API e no Worker.';
    if (e.code === 'issuer_required')
      return 'Cadastre o emitente deste estabelecimento antes de configurar as notificações.';
    if (e.code === 'stale_alert_settings')
      return 'Outra pessoa alterou as preferências. Recarregue os dados antes de salvar.';
    if (e.code === 'invalid_alert_settings')
      return 'Confira os horários, as categorias e as caixas autorizadas.';
  }
  return errorMessage(e);
}
export function AlertSettings({
  base,
  scope,
}: {
  base: string;
  scope: string;
}) {
  const path = base + '/alert-settings';
  const key = ['fiscal-next', scope, path];
  const cache = useQueryClient();
  const query = useQuery({
    queryKey: key,
    queryFn: () => api.get<Settings>(path),
    retry: false,
    refetchOnWindowFocus: false,
  });
  const [draft, setDraft] = useState<Policy>();
  const save = useMutation({
    mutationFn: (policy: Policy) => api.put<Settings>(path, policy),
    retry: false,
    onSuccess: (result) => {
      cache.setQueryData(key, result);
      setDraft(undefined);
    },
  });
  if (!query.data)
    return query.error ? (
      <p role="alert">{problem(query.error)}</p>
    ) : (
      <p>Carregando preferências…</p>
    );
  const { policy, allowed, rules } = query.data;
  const values = draft ?? policy;
  const stale = values.revision !== policy.revision;
  const valid =
    values.recipients.some((x) => allowed.includes(x)) &&
    values.recipients.every((x) => allowed.includes(x)) &&
    values.categories.length > 0 &&
    (!values.enabled ||
      values.minimumPriority === 'warning' ||
      rules.some((x) => x.critical && values.categories.includes(x.key)));
  function update(changes: Partial<Policy>) {
    save.reset();
    setDraft({ ...values, ...changes });
  }
  function toggle(field: 'categories' | 'recipients', item: string) {
    const list = values[field];
    update({
      [field]: list.includes(item)
        ? list.filter((x) => x !== item)
        : [...list, item],
    });
  }
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (valid && !stale && draft && !save.isPending) save.mutate(draft);
  }
  return (
    <form onSubmit={submit} className="max-w-4xl space-y-4">
      <h2 className="text-lg font-semibold">Notificações fiscais por e-mail</h2>
      <p>
        Ajustes deste estabelecimento. O Worker verifica os alertas a cada cinco
        minutos quando o serviço está habilitado no servidor.
      </p>
      <fieldset disabled={save.isPending} className="space-y-4">
        <label className="flex gap-2">
          <input
            type="checkbox"
            checked={values.enabled}
            onChange={(e) => update({ enabled: e.target.checked })}
          />
          Permitir notificações por e-mail
        </label>
        <fieldset className="space-y-2 rounded-lg border p-4">
          <legend className="px-1 font-medium">
            Destinatários autorizados
          </legend>
          {allowed.map((address) => (
            <label className="flex gap-2 break-all" key={address}>
              <input
                type="checkbox"
                checked={values.recipients.includes(address)}
                onChange={() => toggle('recipients', address)}
              />
              {address}
            </label>
          ))}
          {values.recipients.some((x) => !allowed.includes(x)) && (
            <Button
              type="button"
              variant="outline"
              onClick={() =>
                update({
                  recipients: values.recipients.filter((x) =>
                    allowed.includes(x),
                  ),
                })
              }
            >
              Remover destinos sem autorização
            </Button>
          )}
        </fieldset>
        <div className="flex flex-wrap gap-4">
          <label>
            Prioridade mínima
            <select
              className="block rounded border p-2"
              value={values.minimumPriority}
              onChange={(e) => update({ minimumPriority: e.target.value })}
            >
              <option value="warning">Avisos e críticos</option>
              <option value="critical">Somente críticos</option>
            </select>
          </label>
          {(['startMinute', 'endMinute'] as const).map((field) => (
            <label key={field}>
              {field === 'startMinute' ? 'Início' : 'Fim'}
              <input
                required
                type="time"
                step={300}
                className="block rounded border p-2"
                value={time(values[field])}
                onChange={(e) => {
                  if (e.target.value)
                    update({ [field]: minutes(e.target.value) });
                }}
              />
            </label>
          ))}
        </div>
        <p className="text-sm">
          Horário de Brasília, em intervalos de cinco minutos.{' '}
          {values.startMinute === values.endMinute
            ? 'Horários iguais permitem envio o dia todo.'
            : values.startMinute > values.endMinute
              ? 'A janela termina no dia seguinte.'
              : 'O horário de fim fica fora da janela.'}
        </p>
        <fieldset className="grid gap-3 rounded-lg border p-4 md:grid-cols-2">
          <legend className="px-1 font-medium">Categorias</legend>
          {rules.some((rule) => rule.key.startsWith('reference_')) && (
            <p className="text-sm md:col-span-2">
              Os avisos de NCM e CEST dependem do monitor de referências. O e-mail inclui apenas totais.
              Consulte os produtos na Central Fiscal. Uma alteração com produtos afetados gera um alerta crítico.
            </p>
          )}
          {rules.map((rule) => (
            <label key={rule.key} className="flex gap-2">
              <input
                type="checkbox"
                checked={values.categories.includes(rule.key)}
                disabled={
                  !rule.critical && values.minimumPriority === 'critical'
                }
                onChange={() => toggle('categories', rule.key)}
              />
              {rule.label} · {rule.critical ? 'Crítico' : 'Aviso'}
            </label>
          ))}
        </fieldset>
        {values.categories.includes('stock_expiry') && rules.some(r => r.key === 'stock_expiry') &&
          <ExpiryRules path={path} scope={scope} labels={query.data.labels ?? {}} rows={values.expiryWindows ?? []}
            change={expiryWindows => update({ expiryWindows })} />}
        {!valid && (
          <p role="alert">
            Selecione pelo menos um destinatário autorizado e uma categoria
            compatível com a prioridade.
          </p>
        )}
        {stale ? (
          <p role="alert">
            Há uma versão mais recente. Recarregue antes de salvar.
          </p>
        ) : save.error ? (
          <p role="alert">{problem(save.error)}</p>
        ) : save.isSuccess ? (
          <p role="status">Preferências salvas.</p>
        ) : null}
        {query.error && <p role="alert">{problem(query.error)}</p>}
        <div className="flex flex-wrap gap-2">
          <Button
            type="submit"
            disabled={!draft || !valid || stale || query.isFetching}
          >
            Salvar preferências
          </Button>
          <Button
            type="button"
            variant="outline"
            onClick={() => {
              setDraft(undefined);
              save.reset();
              void query.refetch();
            }}
          >
            Descartar e recarregar
          </Button>
        </div>
      </fieldset>
    </form>
  );
}
