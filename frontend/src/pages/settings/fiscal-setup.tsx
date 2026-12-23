import { useState, type FormEvent } from 'react';
import { api, API_URL, ApiError, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useStore } from '@/providers/store-provider';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { validity, type Series } from '../fiscal/fiscal-next';
import { TaxPanel } from './tax-panel';

type Issuer = {
  cnpj: string;
  state: string;
  municipality: string;
  regime: string;
  revision: number;
  stateRegistration?: string;
  municipalRegistration?: string;
  serviceProvider?: string;
};
type Profile = {
  issuer: Issuer;
  certificate?: { validUntil: string; fingerprint: string };
  series: (Series & { lastNumber: number })[];
};
type Device = {
  id: string;
  name?: string;
  platform: string;
  revokedAt?: string;
};
const states =
  'AC AL AP AM BA CE DF ES GO MA MT MS MG PA PB PR PE PI RJ RN RS RO RR SC SP SE TO'.split(
    ' ',
  );
const panel = 'rounded-xl border p-5 space-y-4';
const grid =
  'grid gap-4 md:grid-cols-2 [&_select]:block [&_select]:w-full [&_select]:rounded-md [&_select]:border [&_select]:p-2';
const uuid7 =
  /^[a-f0-9]{8}-[a-f0-9]{4}-7[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/i;

export function FiscalSetup() {
  const { company, user, can } = useAuth();
  const { storeId } = useStore();
  if (!company || !user || !storeId)
    return (
      <p>Selecione um estabelecimento para configurar a emissão fiscal.</p>
    );
  const scope = [company.id, user.id, storeId].join('/');
  return (
    <Setup
      key={scope}
      scope={scope}
      base={'/fiscal/establishments/' + storeId}
      manage={can('fiscal.manage')}
    />
  );
}

function Setup({
  scope,
  base,
  manage,
}: {
  scope: string;
  base: string;
  manage: boolean;
}) {
  const cache = useQueryClient();
  const [model, setModel] = useState('65');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [failure, setFailure] = useState('');
  const profile = useQuery({
    queryKey: ['fiscal-setup', scope],
    retry: false,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    queryFn: async () => {
      try {
        return await api.get<Profile>(base);
      } catch (e) {
        if (e instanceof ApiError && e.status === 404) return null;
        throw e;
      }
    },
  });
  const issuer = profile.data?.issuer;
  const cert = profile.data?.certificate;
  const series = profile.data?.series ?? [];
  const offline = issuer?.state === 'SP' && !!issuer.stateRegistration?.trim();
  const devices = useQuery({
    queryKey: ['fiscal-setup-devices', scope],
    enabled: manage && offline && model === '65',
    retry: false,
    queryFn: () => api.get<Device[]>('/sync/devices'),
  });
  const terminals =
    devices.data?.filter((d) => !d.revokedAt && uuid7.test(d.id)) ?? [];

  async function save(
    event: FormEvent<HTMLFormElement>,
    kind: 'issuer' | 'certificate' | 'series',
  ) {
    event.preventDefault();
    if (!manage || busy) return;
    const form = event.currentTarget;
    const data = new FormData(form);
    const field = (key: string) => String(data.get(key) ?? '').trim();
    setMessage('');
    setFailure('');
    setBusy(true);
    try {
      if (kind === 'issuer') {
        const cnpj = field('cnpj')
          .replace(/[.\/\s-]/g, '')
          .toUpperCase();
        if (
          !issuer &&
          !window.confirm(
            'Confirmar o CNPJ ' +
              cnpj +
              '? Ele ficará vinculado ao estabelecimento e não poderá ser alterado nesta tela.',
          )
        )
          return;
        await api.put(base, {
          cnpj,
          state: field('state'),
          municipality: field('municipality'),
          regime: field('regime'),
          revision: issuer?.revision ?? 0,
          stateRegistration: field('stateRegistration') || null,
          municipalRegistration: field('municipalRegistration') || null,
          serviceProvider: field('serviceProvider') || null,
        });
        setMessage('Emitente salvo.');
      } else if (kind === 'certificate') {
        const file = data.get('file');
        form.reset();
        if (
          !(file instanceof File) ||
          !/\.pfx$/i.test(file.name) ||
          !file.size ||
          file.size >= 1048576
        ) {
          setFailure(
            'Escolha um arquivo A1 .pfx não vazio. O envio completo deve caber em 1 MiB.',
          );
          return;
        }
        const target = new URL(API_URL, window.location.href);
        const localProxy =
          import.meta.env.DEV &&
          target.origin === window.location.origin &&
          ['localhost', '127.0.0.1', '[::1]'].includes(target.hostname);
        if (!window.isSecureContext || (target.protocol !== 'https:' && !localProxy)) {
          setFailure('A importação de certificado exige uma conexão HTTPS.');
          return;
        }
        if (
          cert &&
          !window.confirm('Substituir o certificado A1 deste estabelecimento?')
        )
          return;
        data.set('previousFingerprint', cert?.fingerprint ?? '');
        await api.put(base + '/certificate', data);
        setMessage('Certificado importado.');
      } else {
        const number = Number(field('series'));
        const terminalId = field('terminalId') || null;
        if (
          series.some(
            (s) =>
              s.model === Number(model) &&
              s.series === number &&
              s.environment === 'homologation',
          )
        ) {
          setFailure('Esta série já existe para o modelo selecionado.');
          return;
        }
        if (
          terminalId &&
          (!offline ||
            model !== '65' ||
            !terminals.some((d) => d.id === terminalId))
        ) {
          setFailure('Selecione um terminal ativo.');
          return;
        }
        if (
          terminalId &&
          !window.confirm(
            'Reservar a série ' +
              number +
              ' exclusivamente para o terminal ' +
              terminalId +
              '? A central não poderá numerar documentos nessa série.',
          )
        )
          return;
        await api.post(base + '/series', {
          model: Number(model),
          series: number,
          environment: 'homologation',
          terminalId,
        });
        form.reset();
        setMessage('Série criada em homologação.');
      }
      await Promise.all([
        profile.refetch(),
        cache.invalidateQueries({ queryKey: ['fiscal-next', scope, base] }),
      ]);
    } catch (e) {
      setFailure(
        kind === 'certificate' && e instanceof ApiError && e.status === 409
          ? 'O certificado mudou. Recarregue os dados antes de substituir.'
          : kind === 'certificate'
            ? 'Falha na importação. Confira o arquivo, a senha, o CNPJ, a validade e a configuração fiscal do servidor.'
            : e instanceof ApiError && e.status === 409
              ? 'Conflito de cadastro. Recarregue os dados e confira a revisão antes de tentar novamente.'
              : errorMessage(e),
      );
    } finally {
      setBusy(false);
    }
  }
  if (profile.isPending) return <p>Consultando emitente…</p>;
  if (profile.error)
    return (
      <p role="alert">
        {errorMessage(profile.error)}{' '}
        <Button onClick={() => void profile.refetch()}>Tentar novamente</Button>
      </p>
    );
  return (
    <main className="space-y-5 p-5">
      <header className="flex flex-wrap justify-between gap-3">
        <div>
          <h1 className="text-xl font-semibold">Configuração fiscal</h1>
          <p>
            Homologação ·{' '}
            {manage ? 'Configuração por estabelecimento' : 'Somente leitura'}
          </p>
        </div>
        <Button
          variant="outline"
          disabled={busy || profile.isFetching}
          onClick={() => {
            setFailure('');
            setMessage('');
            void profile.refetch();
            if (manage && offline && model === '65') void devices.refetch();
          }}
        >
          Recarregar dados
        </Button>
      </header>
      {failure && (
        <p role="alert" className="text-destructive">
          {failure}
        </p>
      )}
      {message && <p role="status">{message}</p>}
      {!issuer && !manage ? (
        <p>Emitente ainda não cadastrado.</p>
      ) : (
        <form
          key={issuer?.revision ?? 0}
          className={panel}
          onSubmit={(e) => void save(e, 'issuer')}
        >
          <h2 className="font-semibold">
            Emitente · {issuer ? 'Revisão ' + issuer.revision : 'Novo cadastro'}
          </h2>
          <fieldset
            className={grid}
            disabled={!manage || busy || profile.isFetching}
          >
            <label>
              CNPJ
              <Input
                name="cnpj"
                required
                readOnly={!!issuer}
                defaultValue={issuer?.cnpj}
                maxLength={18}
              />
            </label>
            <label>
              Regime
              <select
                name="regime"
                required
                defaultValue={issuer?.regime ?? ''}
              >
                <option value="">Selecione</option>
                <option value="mei">MEI</option>
                <option value="simples_nacional">Simples Nacional</option>
              </select>
            </label>
            <label>
              UF
              <select name="state" required defaultValue={issuer?.state ?? ''}>
                <option value="">Selecione</option>
                {states.map((s) => (
                  <option key={s}>{s}</option>
                ))}
              </select>
            </label>
            <label>
              Município · código IBGE
              <Input
                name="municipality"
                inputMode="numeric"
                required
                pattern="[0-9]{7}"
                maxLength={7}
                defaultValue={issuer?.municipality}
              />
            </label>
            <label>
              Inscrição estadual
              <Input
                name="stateRegistration"
                maxLength={32}
                defaultValue={issuer?.stateRegistration ?? ''}
              />
            </label>
            <label>
              Inscrição municipal
              <Input
                name="municipalRegistration"
                maxLength={32}
                defaultValue={issuer?.municipalRegistration ?? ''}
              />
            </label>
            <label>
              Provedor NFS-e
              <select
                name="serviceProvider"
                defaultValue={issuer?.serviceProvider ?? ''}
              >
                <option value="">Sem configuração</option>
                <option value="national">Nacional</option>
              </select>
            </label>
            {manage && (
              <Button type="submit" className="self-end">
                Salvar emitente
              </Button>
            )}
          </fieldset>
        </form>
      )}
      {issuer && (
        <>
          <section className={panel}>
            <h2 className="font-semibold">
              Certificado digital · {validity(cert?.validUntil)}
            </h2>
            {cert && (
              <p className="break-all">
                Validade até {new Date(cert.validUntil).toLocaleString('pt-BR')}{' '}
                · Impressão digital {cert.fingerprint}
              </p>
            )}
            {manage && (
              <form
                onSubmit={(e) => void save(e, 'certificate')}
                autoComplete="off"
              >
                <fieldset
                  className={grid}
                  disabled={busy || profile.isFetching}
                >
                  <label>
                    Arquivo A1 · envio até 1 MiB
                    <Input
                      type="file"
                      name="file"
                      required
                      accept=".pfx"
                    />
                  </label>
                  <label>
                    Senha do certificado
                    <Input
                      type="password"
                      name="password"
                      autoComplete="new-password"
                      required
                      maxLength={1024}
                    />
                  </label>
                  <Button type="submit">
                    {cert ? 'Substituir A1' : 'Importar A1'}
                  </Button>
                </fieldset>
              </form>
            )}
          </section>
          <section className={panel}>
            <h2 className="font-semibold">Séries em homologação</h2>
            {series.length === 0 && <p>Nenhuma série cadastrada.</p>}
            {series.map((s) => (
              <div className="border-b pb-3 break-all" key={s.id}>
                <strong>
                  {s.model === 65 ? 'NFC-e' : 'NF-e'} · Série {s.series}
                </strong>{' '}
                · Último número {s.lastNumber}
                <p>
                  {s.terminalId ? 'Terminal ' + s.terminalId : 'Central'} · ID
                  da série {s.id}
                </p>
              </div>
            ))}
            {manage && (
              <form
                className="space-y-3"
                onSubmit={(e) => void save(e, 'series')}
              >
                <p>
                  O perfil offline exige NFC-e de SP, inscrição estadual e A1
                  válido. A lista inclui terminais ativos da sua conta com UUID
                  v7.
                </p>
                {devices.error && (
                  <p role="alert">{errorMessage(devices.error)}</p>
                )}
                <fieldset
                  className={grid}
                  disabled={busy || profile.isFetching}
                >
                  <label>
                    Modelo
                    <select
                      value={model}
                      onChange={(e) => setModel(e.target.value)}
                    >
                      <option value="65">NFC-e · 65</option>
                      <option value="55">NF-e · 55</option>
                    </select>
                  </label>
                  <label>
                    Série · 1 a 889
                    <Input
                      name="series"
                      type="number"
                      required
                      min={1}
                      max={889}
                    />
                  </label>
                  {model === '65' && offline && (
                    <label>
                      Numeração
                      <select name="terminalId">
                        <option value="">Central</option>
                        {terminals.map((d) => (
                          <option key={d.id} value={d.id}>
                            {d.name} · {d.platform} · {d.id}
                          </option>
                        ))}
                      </select>
                    </label>
                  )}
                  <Button type="submit" className="self-end">
                    Criar série
                  </Button>
                </fieldset>
              </form>
            )}
          </section>
          <TaxPanel
            key={issuer.revision}
            scope={scope}
            base={base}
            issuer={issuer}
            states={states}
          />
        </>
      )}
    </main>
  );
}
