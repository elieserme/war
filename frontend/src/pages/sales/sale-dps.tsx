import { useRef, useState, type FormEvent } from 'react';
import { api, ApiError } from '@/api/client';
import { useMutation } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { operationId } from '../fiscal/fiscal-next';
import { downloadXml } from '../fiscal/fiscal-receipt';
import { explain } from '../settings/tax-panel';
import { SefinStatus } from './sefin-status';

type Props = { base: string; refresh: (id: string) => void };
const problems: Record<string, string> = {
  invalid_dps_municipality:
    'Confira a UF e o código IBGE da prestação e do emitente.',
  invalid_dps_customer: 'Confira o CPF ou CNPJ do tomador.',
  invalid_dps_service_code:
    'A DPS exige um único código nacional de seis dígitos.',
  unsupported_dps_regime: 'Confira o regime de apuração do prestador.',
  dps_schema_invalid:
    'O XML não passou na validação do leiaute nacional 1.02. Confira os cadastros.',
  dps_number_used: 'A série e o número já foram usados por este prestador.',
  certificate_required:
    'Cadastre um certificado A1 de teste válido no estabelecimento.',
  source_changed:
    'Confira a situação da venda e o histórico antes de tentar novamente.',
  source_already_linked:
    'Já existe um documento de serviço vinculado. Atualize o histórico.',
};
function problem(e: unknown) {
  return (e instanceof ApiError && problems[e.code ?? '']) || explain(e);
}
export function ArchiveService({
  base,
  refresh,
  saleId,
  serviceOrderId,
  context,
  codes,
}: Props & {
  saleId: string;
  serviceOrderId?: string;
  context: Record<string, string | null>;
  codes: (string | undefined)[];
}) {
  const [id] = useState(operationId);
  const save = useMutation({
    retry: false,
    mutationFn: () =>
      api.post<{ id: string }>(base + '/simulation/documents', {
        id,
        model: 'nfse',
        ...(serviceOrderId ? { serviceOrderId } : { saleId }),
        recipient: context.recipient,
        destination: context.destination,
        municipality: context.municipality,
      }),
    onSuccess: (d) => refresh(d.id),
  });
  if (new Set(codes).size !== 1 || !/^\d{6}$/.test(codes[0] ?? ''))
    return <p role="alert">{problems.invalid_dps_service_code}</p>;
  return (
    <div className="space-y-2">
      <p>
        NFS-e Nacional · Teste local. Apenas os serviços serão recalculados e
        arquivados. As mercadorias permanecem separadas.
      </p>
      <Button
        type="button"
        disabled={save.isPending || save.isSuccess}
        onClick={() => save.mutate()}
      >
        Arquivar serviços para DPS
      </Button>
      {save.error && <p role="alert">{problem(save.error)}</p>}
    </div>
  );
}
export function Declaration({
  base,
  refresh,
  id,
  status,
  issue,
  regime,
  numberId,
  manage = false,
  scope = [base, id],
}: Props & {
  id: string;
  status: string;
  issue: boolean;
  regime?: string;
  numberId?: string;
  manage?: boolean;
  scope?: unknown[];
}) {
  const identity = useRef({ key: '', id: '' });
  const docs = base + '/simulation/documents';
  const sign = useMutation({
    retry: false,
    mutationFn: (body: object) => api.post(docs + '/' + id + '/dps', body),
    onSuccess: () => refresh(id),
  });
  const file = useMutation({
    retry: false,
    mutationFn: () => downloadXml(docs, id),
  });
  const mei = regime === 'mei';
  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const data = new FormData(e.currentTarget);
    if (!data.has('confirm') || sign.isPending || sign.isSuccess) return;
    const body = {
      series: Number(data.get('series')),
      number: Number(data.get('number')),
      assessmentMode: mei ? null : 1,
    };
    const key = JSON.stringify(body);
    if (key !== identity.current.key)
      identity.current = { key, id: operationId() };
    sign.mutate({ ...body, id: identity.current.id });
  }
  return (
    <div className="space-y-2">
      <p className="font-semibold">NFS-e Nacional · DPS 1.02 · Homologação</p>
      {status === 'dps_signed' || status.startsWith('nfse_') ? (
        <>
          <p className="break-all">{numberId}</p>
          <Button
            type="button"
            disabled={file.isPending}
            onClick={() => file.mutate()}
          >
            Baixar DPS assinada
          </Button>
          {file.error && <p role="alert">{problem(file.error)}</p>}
          <SefinStatus
            id={id}
            status={status}
            base={base}
            scope={scope}
            issue={issue}
            manage={manage}
            refresh={refresh}
          />
        </>
      ) : status === 'requested' ? (
        <>
          <p>
            Serviços arquivados. A assinatura gera o XML local e vincula a série
            e o número ao prestador.
          </p>
          {issue && (mei || regime === 'simples_nacional') && (
            <form onSubmit={submit}>
              <fieldset
                className="space-y-2"
                disabled={sign.isPending || sign.isSuccess}
              >
                <label className="block">
                  Série DPS
                  <Input
                    name="series"
                    required
                    type="text"
                    inputMode="numeric"
                    pattern="[1-9][0-9]{0,3}|[1-8][0-9]{4}"
                  />
                </label>
                <label className="block">
                  Número DPS
                  <Input
                    name="number"
                    required
                    type="text"
                    inputMode="numeric"
                    pattern="[1-9][0-9]{0,14}"
                  />
                </label>
                <label className="block">
                  <input type="checkbox" name="confirm" required /> Confirmo a
                  simulação de serviço tributável sem retenção de ISS, sem
                  regime especial,{' '}
                  {mei
                    ? 'para MEI'
                    : 'com tributos federais e municipais apurados pelo Simples Nacional'}
                  .
                </label>
                <Button type="submit">Assinar DPS com A1</Button>
                {sign.error && <p role="alert">{problem(sign.error)}</p>}
              </fieldset>
            </form>
          )}
        </>
      ) : (
        <p>Simulação anterior · {status}</p>
      )}
    </div>
  );
}
