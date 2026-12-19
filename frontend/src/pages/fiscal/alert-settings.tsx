import { useState, type FormEvent } from 'react';
import { api, ApiError, errorMessage } from '@/api/client';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';

type Policy = {
  revision: number;
  enabled: boolean;
  recipients: string[];
  minimumPriority: string;
  startMinute: number;
  endMinute: number;
  categories: string[];
};
type Settings = {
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
