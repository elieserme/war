import { api } from '@/api/client';
import { useQuery } from '@tanstack/react-query';

const warnings: Record<string, string> = {
  rejected: 'Rejeições',
  overdue: 'Fila fiscal atrasada',
  repeated: 'Tentativas fiscais sem resolução',
  mail_failed: 'Falhas de e-mail',
  mail_overdue: 'E-mails atrasados',
  mail_repeated: 'E-mails com falhas repetidas',
};
export function FiscalAlerts({
  totals,
  manage,
  open,
  disabled,
}: {
  totals: Record<string, number>;
  manage: boolean;
  open: (filter: string) => void;
  disabled?: boolean;
}) {
  const active = Object.entries(warnings).filter(
    ([key]) => (manage || !key.startsWith('mail')) && totals[key] > 0,
  );
  if (!active.length) return null;
  return (
    <aside
      aria-label="Alertas fiscais"
      className="space-y-2 rounded-xl border border-amber-500/60 bg-amber-500/5 p-4"
    >
      <h2 className="font-semibold">Alertas fiscais</h2>
      <div className="flex flex-wrap gap-2" aria-live="polite">
        {active.map(([key, label]) => (
          <button
            type="button"
            key={key}
            disabled={disabled}
            onClick={() => open(key)}
            className="rounded-lg border border-amber-600/60 px-3 py-2 text-left hover:underline"
          >
            <strong>{totals[key]}</strong> · {label}
          </button>
        ))}
      </div>
      {active.some(([key]) => key.endsWith('overdue')) && (
        <p className="text-sm">
          Há tarefas com pelo menos 15 minutos de atraso. Confira o Worker e a
          próxima tentativa antes de reenviar.
        </p>
      )}
      {active.some(([key]) => key.endsWith('repeated')) && (
        <p className="text-sm">
          Três ou mais tentativas sem conclusão. Confira a resposta do serviço
          antes de intervir.
        </p>
      )}
    </aside>
  );
}
export function CenterAlerts({
  base,
  scope,
  manage,
  open,
  disabled,
}: {
  base: string;
  scope: string;
  manage: boolean;
  open: (filter: string) => void;
  disabled: boolean;
}) {
  const result = useQuery({
    queryKey: ['fiscal-next', scope, 'monitor', manage, '', 'all', undefined],
    queryFn: () =>
      api.get<{ totals: Record<string, number> }>(base + '/monitor'),
    retry: false,
    refetchInterval: 60000,
  });
  if (result.error)
    return (
      <p role="alert">
        Não foi possível atualizar os alertas fiscais. Use Atualizar para tentar
        novamente.
      </p>
    );
  return result.data ? (
    <FiscalAlerts
      totals={result.data.totals}
      manage={manage}
      open={open}
      disabled={disabled}
    />
  ) : null;
}
