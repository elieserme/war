/**
 * Configurações > Fiscal (11 §7): what the company issues (NF-e, NFS-e), in which environment, the
 * defaults of the documents, the login of the prefecture when the city asks one, and the
 * certificate A1, sent to the ACBr API (the file and the password are not kept here). Editing asks
 * fiscal.manage; fiscal.read only reads.
 */
import { useRef, useState } from 'react';
import { api, errorMessage } from '@/api/client';
import {
  certificateProblem,
  certificateState,
  discardBody,
  ENVIRONMENT_LABEL,
  fiscalBody,
  fiscalValues,
  goesToProduction,
  MISSING,
  SPECIAL_REGIME,
  type FiscalCertificate,
  type FiscalEnvironment,
  type FiscalEvent,
  type FiscalSettings,
  type FiscalValues,
  type NfceStation,
} from '@/api/fiscal';
import { useAuth } from '@/auth/auth-context';
import { PageToolbar } from '@/layouts/app/components/page-header';
import { formatCnpj } from '@/shared/documents';
import { formatDate, formatDateTime } from '@/shared/format';
import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Ban, FileKey2, LoaderCircle, ShieldCheck, Trash2, Upload } from '@/components/icons';
import { useForm } from 'react-hook-form';
import { Link } from 'react-router';
import { toast } from 'sonner';
import { z } from 'zod';
import { applyApiErrors } from '@/lib/forms';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Form } from '@/components/ui/form';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { useConfirm } from '@/components/erp/confirm-dialog';
import {
  CheckboxField,
  DecimalField,
  FormSection,
  SelectField,
  SwitchField,
  TextareaField,
  TextField,
} from '@/components/erp/fields';
import { FormAlert } from '@/components/erp/form-alert';
import { ServiceCodeField } from '@/components/erp/service-code-field';

const KEY = ['fiscal', 'settings'];
const environments = Object.entries(ENVIRONMENT_LABEL).map(([value, label]) => ({ value, label }));

/**
 * The environments of the NFS-e the city offers (11 §10): a prefecture without homologação at the
 * ACBr API leaves only produção; unknown (not synced yet), both.
 */
export function nfseEnvironments(cityEnvironments: string[]) {
  return cityEnvironments.length > 0 && !cityEnvironments.includes('homologacao')
    ? environments.filter((option) => option.value === 'producao')
    : environments;
}
const integer = (low: number, high: number, message: string) =>
  z
    .string()
    .trim()
    .refine((value) => /^\d+$/.test(value) && Number(value) >= low && Number(value) <= high, message);

const schema = z.object({
  nfe: z.object({
    enabled: z.boolean(),
    environment: z.enum(['homologacao', 'producao']),
    series: integer(0, 889, 'A série vai de 0 a 889.'),
    nextNumberHomologacao: integer(1, 999_999_999, 'Um número a partir de 1.'),
    nextNumberProducao: integer(1, 999_999_999, 'Um número a partir de 1.'),
    operationNature: z.string().trim().min(1, 'Informe a natureza da operação.').max(60),
    cfopInternal: z.string().trim().regex(/^5\d{3}$/, 'Quatro dígitos, começando com 5.'),
    cfopInterstate: z.string().trim().regex(/^6\d{3}$/, 'Quatro dígitos, começando com 6.'),
    additionalInfo: z.string().max(2000),
  }),
  nfce: z
    .object({
      enabled: z.boolean(),
      environment: z.enum(['homologacao', 'producao']),
      series: integer(0, 889, 'A série vai de 0 a 889.'),
      nextNumberHomologacao: integer(1, 999_999_999, 'Um número a partir de 1.'),
      nextNumberProducao: integer(1, 999_999_999, 'Um número a partir de 1.'),
      cscId: z.string().trim(),
      csc: z.string().max(50, 'O CSC tem até 50 caracteres.'),
      clearCsc: z.boolean(),
    })
    .refine(
      (n) => n.clearCsc || n.csc.trim() === '' || (/^\d+$/.test(n.cscId) && Number(n.cscId) >= 1 && Number(n.cscId) <= 999_999),
      { path: ['cscId'], message: 'Informe o identificador do CSC (1 a 999999).' },
    ),
  nfse: z.object({
    enabled: z.boolean(),
    environment: z.enum(['homologacao', 'producao']),
    nationalCode: z
      .string()
      .refine((value) => value.trim() === '' || value.replace(/\D/g, '').length === 6, 'O código tem 6 dígitos.'),
    municipalCode: z.string().max(20),
    issRate: z.string().refine((value) => {
      if (value.trim() === '') return true;
      const rate = Number(value.replace(',', '.'));
      return /^\d+([.,]\d{1,2})?$/.test(value.trim()) && rate >= 0 && rate <= 5;
    }, 'De 0 a 5%, com até 2 casas.'),
    specialRegime: z.string(),
  }),
}) satisfies z.ZodType<FiscalValues>;

function EnvironmentBadge({ environment }: { environment: string }) {
  return environment === 'producao' ? (
    <Badge variant="success">Produção</Badge>
  ) : (
    <Badge variant="warning">Homologação</Badge>
  );
}

function Missing({ settings }: { settings: FiscalSettings }) {
  if (!settings.available) {
    return (
      <Alert variant="destructive" className="mb-4">
        <AlertTriangle />
        <AlertTitle>A emissão fiscal não está disponível</AlertTitle>
        <AlertDescription>O serviço de emissão ainda não foi configurado. Fale com o suporte.</AlertDescription>
      </Alert>
    );
  }
  if (settings.missing.length === 0) return null;
  const company = settings.missing.some((code) => MISSING[code].company);
  return (
    <Alert variant="info" className="mb-4">
      <AlertTriangle />
      <AlertTitle>Para emitir, falta</AlertTitle>
      <AlertDescription>
        <ul className="list-disc ps-4">
          {settings.missing.map((code) => (
            <li key={code}>{MISSING[code].text}</li>
          ))}
        </ul>
        {company && (
          <Link to="/settings/company" className="mt-1 font-medium underline underline-offset-2">
            Completar o cadastro da empresa
          </Link>
        )}
      </AlertDescription>
    </Alert>
  );
}

function CertificateDialog({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const queryClient = useQueryClient();
  const [file, setFile] = useState<File | null>(null);
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const send = useMutation({
    mutationFn: () => {
      const body = new FormData();
      body.append('password', password);
      body.append('file', file as File);
      return api.put<FiscalSettings>('/fiscal/certificate', body);
    },
    onSuccess: (saved) => {
      queryClient.setQueryData(KEY, saved);
      toast.success('Certificado digital enviado.');
      close(false);
    },
    onError: (e) => setError(errorMessage(e)),
  });
  const close = (next: boolean) => {
    if (!next) {
      setFile(null);
      setPassword('');
      setError(null);
    }
    onOpenChange(next);
  };
  const submit = (event: React.FormEvent) => {
    event.preventDefault();
    const problem = certificateProblem(file, password);
    if (problem) return setError(problem);
    setError(null);
    send.mutate();
  };
  return (
    <Dialog open={open} onOpenChange={close}>
      <DialogContent className="sm:max-w-md">
        <form onSubmit={submit} noValidate className="grid gap-4">
          <DialogHeader>
            <DialogTitle>Certificado digital A1</DialogTitle>
            <DialogDescription>
              O arquivo e a senha vão direto para o serviço de emissão e não ficam guardados aqui. O certificado deve ser
              da empresa (o mesmo CNPJ) e estar dentro da validade.
            </DialogDescription>
          </DialogHeader>
          <FormAlert message={error} onClose={() => setError(null)} />
          <div className="space-y-2">
            <Label htmlFor="certificate-file">Arquivo (.pfx ou .p12)</Label>
            <Input
              id="certificate-file"
              type="file"
              accept=".pfx,.p12,application/x-pkcs12"
              onChange={(event) => setFile(event.target.files?.[0] ?? null)}
            />
          </div>
          <div className="space-y-2">
            <Label htmlFor="certificate-password">Senha do certificado</Label>
            <Input
              id="certificate-password"
              type="password"
              autoComplete="off"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
            />
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => close(false)}>
              Cancelar
            </Button>
            <Button type="submit" disabled={send.isPending}>
              {send.isPending ? <LoaderCircle className="animate-spin" /> : <Upload />} Enviar
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

function Row({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div className="space-y-0.5">
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className="text-sm break-words text-foreground">{children}</dd>
    </div>
  );
}

function CertificateCard({ certificate, editable }: { certificate: FiscalCertificate | null; editable: boolean }) {
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const [sending, setSending] = useState(false);
  const state = certificateState(certificate);
  const remove = () =>
    confirm({
      title: 'Remover o certificado digital?',
      description: 'Sem ele, nenhuma nota fiscal pode ser emitida.',
      confirmLabel: 'Remover',
      destructive: true,
      action: async () => {
        await api.delete('/fiscal/certificate');
        await queryClient.invalidateQueries({ queryKey: KEY });
        toast.success('Certificado removido.');
      },
    });
  return (
    <FormSection
      title="Certificado digital"
      description="O certificado A1 da empresa (e-CNPJ), que assina as notas. Renove antes do vencimento: avisamos 30, 7 e 1 dia antes."
      action={
        editable && (
          <div className="flex flex-wrap gap-2 pt-2">
            <Button type="button" size="sm" variant="outline" onClick={() => setSending(true)}>
              <Upload /> {certificate ? 'Trocar' : 'Enviar certificado'}
            </Button>
            {certificate && (
              <Button type="button" size="sm" variant="ghost" onClick={remove}>
                <Trash2 /> Remover
              </Button>
            )}
          </div>
        )
      }
    >
      <div className="flex items-center gap-3 sm:col-span-2">
        <div className="flex size-10 shrink-0 items-center justify-center rounded-lg bg-muted">
          {certificate ? <ShieldCheck className="size-5" /> : <FileKey2 className="size-5 text-muted-foreground" />}
        </div>
        <Badge variant={state.tone}>{state.label}</Badge>
      </div>
      {certificate && (
        <dl className="grid gap-4 sm:col-span-2 sm:grid-cols-2">
          <Row label="Titular">{certificate.subject ?? '—'}</Row>
          <Row label="CNPJ">{certificate.cnpj ? formatCnpj(certificate.cnpj) : '—'}</Row>
          <Row label="Validade">
            {certificate.validFrom ? `${formatDate(certificate.validFrom)} a ` : 'Até '}
            {formatDate(certificate.validUntil)}
          </Row>
          <Row label="Emissor">{certificate.issuer ?? '—'}</Row>
        </dl>
      )}
      <CertificateDialog open={sending} onOpenChange={setSending} />
    </FormSection>
  );
}

function PrefectureSection({ settings, editable }: { settings: FiscalSettings; editable: boolean }) {
  const queryClient = useQueryClient();
  const asks = settings.nfse.cityCredentials;
  const [values, setValues] = useState({ login: '', password: '', token: '' });
  const save = useMutation({
    mutationFn: () => api.put<FiscalSettings>('/fiscal/prefecture-credentials', values),
    onSuccess: (saved) => {
      queryClient.setQueryData(KEY, saved);
      setValues({ login: '', password: '', token: '' });
      toast.success('Credenciais da prefeitura salvas.');
    },
    onError: (e) => toast.error(errorMessage(e)),
  });
  if (asks.length === 0) return null;
  const field = (name: 'login' | 'password' | 'token', label: string) => (
    <div className="space-y-2">
      <Label htmlFor={`prefecture-${name}`}>{label}</Label>
      <Input
        id={`prefecture-${name}`}
        type={name === 'login' ? 'text' : 'password'}
        autoComplete="off"
        disabled={!editable}
        value={values[name]}
        onChange={(event) => setValues({ ...values, [name]: event.target.value })}
      />
    </div>
  );
  return (
    <FormSection
      title="Prefeitura"
      description={
        settings.nfse.prefectureCredentialsSet
          ? 'As credenciais já foram enviadas. Preencha de novo só para trocá-las.'
          : 'A prefeitura da cidade pede um acesso próprio para a NFS-e, além do certificado.'
      }
      action={
        editable && (
          <Button
            type="button"
            size="sm"
            variant="outline"
            className="mt-2"
            disabled={save.isPending}
            onClick={() => save.mutate()}
          >
            {save.isPending && <LoaderCircle className="animate-spin" />} Salvar credenciais
          </Button>
        )
      }
    >
      {asks.some((c) => c.toLowerCase().includes('login')) && field('login', 'Usuário')}
      {asks.some((c) => c.toLowerCase().includes('senha')) && field('password', 'Senha')}
      {asks.some((c) => c.toLowerCase().includes('token')) && field('token', 'Token')}
    </FormSection>
  );
}

function FiscalForm({ settings }: { settings: FiscalSettings }) {
  const { can } = useAuth();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const editable = can('fiscal.manage') && settings.available;
  const [error, setError] = useState<string | null>(null);
  const form = useForm<FiscalValues>({ resolver: zodResolver(schema), defaultValues: fiscalValues(settings) });
  const saved = useRef(settings);
  const save = useMutation({
    mutationFn: ({ values, production }: { values: FiscalValues; production: boolean }) =>
      api.put<FiscalSettings>('/fiscal/settings', fiscalBody(values, production)),
    onSuccess: (next) => {
      saved.current = next;
      queryClient.setQueryData(KEY, next);
      form.reset(fiscalValues(next));
      toast.success(next.syncedAt ? 'Configuração fiscal salva.' : 'Salva. Complete o cadastro da empresa para enviá-la.');
    },
    onError: (e) => setError(applyApiErrors(form, e)),
  });
  const submit = async (values: FiscalValues) => {
    setError(null);
    const going = goesToProduction(saved.current, values);
    if (going.length === 0) return save.mutate({ values, production: false });
    const ok = await confirm({
      title: `Emitir ${going.join(' e ')} em produção?`,
      description: 'Em produção as notas têm valor fiscal e são enviadas à SEFAZ e à prefeitura. Teste em homologação antes.',
      confirmLabel: 'Passar para produção',
    });
    if (ok) save.mutate({ values, production: true });
  };
  const control = form.control;
  const disabled = !editable;
  const nfeOn = form.watch('nfe.enabled');
  const nfceOn = form.watch('nfce.enabled');
  const clearCsc = form.watch('nfce.clearCsc');
  const nfseOn = form.watch('nfse.enabled');
  const nfseOptions = nfseEnvironments(settings.nfse.cityEnvironments);
  const noHomologation = nfseOptions.length === 1;
  const nfseEnvironment = form.watch('nfse.environment');
  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(submit)} noValidate>
        <PageToolbar
          description="A emissão de NF-e, NFC-e e NFS-e, o ambiente e o certificado digital da empresa."
          actions={
            editable && (
              <Button type="submit" disabled={save.isPending || !form.formState.isDirty}>
                {save.isPending && <LoaderCircle className="animate-spin" />} Salvar
              </Button>
            )
          }
        />
        <Missing settings={settings} />
        <FormAlert message={error} onClose={() => setError(null)} />
        <Card>
          <CardContent className="p-5 lg:p-7.5">
            <CertificateCard certificate={settings.certificate} editable={editable} />
            <FormSection
              title={
                <span className="flex items-center gap-2">
                  NF-e <EnvironmentBadge environment={settings.nfe.environment} />
                </span>
              }
              description="A nota fiscal eletrônica das vendas de mercadorias (Simples Nacional e MEI)."
            >
              <SwitchField
                className="sm:col-span-2"
                control={control}
                name="nfe.enabled"
                label="Emitir NF-e"
                description="Mostra o botão Emitir NF-e nas vendas."
                disabled={disabled}
              />
              {nfeOn && (
                <>
                  <SelectField
                    control={control}
                    name="nfe.environment"
                    label="Ambiente"
                    options={environments}
                    disabled={disabled}
                  />
                  <TextField control={control} name="nfe.series" label="Série" inputMode="numeric" disabled={disabled} />
                  <TextField
                    control={control}
                    name="nfe.nextNumberHomologacao"
                    label="Próximo número (homologação)"
                    inputMode="numeric"
                    disabled={disabled}
                  />
                  <TextField
                    control={control}
                    name="nfe.nextNumberProducao"
                    label="Próximo número (produção)"
                    description="Se a empresa já emitia em outro sistema, continue a numeração dele."
                    inputMode="numeric"
                    disabled={disabled}
                  />
                  <TextField
                    className="sm:col-span-2"
                    control={control}
                    name="nfe.operationNature"
                    label="Natureza da operação"
                    disabled={disabled}
                  />
                  <TextField
                    control={control}
                    name="nfe.cfopInternal"
                    label="CFOP dentro do estado"
                    inputMode="numeric"
                    maxLength={4}
                    disabled={disabled}
                  />
                  <TextField
                    control={control}
                    name="nfe.cfopInterstate"
                    label="CFOP para outro estado"
                    description="O CFOP do produto, quando informado, vale mais."
                    inputMode="numeric"
                    maxLength={4}
                    disabled={disabled}
                  />
                  <TextareaField
                    className="sm:col-span-2"
                    control={control}
                    name="nfe.additionalInfo"
                    label="Informações complementares"
                    description="Saem em todas as notas, depois do texto do Simples Nacional."
                    disabled={disabled}
                  />
                </>
              )}
            </FormSection>
            <FormSection
              title={
                <span className="flex items-center gap-2">
                  NFC-e <EnvironmentBadge environment={settings.nfce.environment} />
                </span>
              }
              description="A nota do consumidor das vendas presenciais (balcão, PDV e fora da loja), com o QR code no cupom. Usa a natureza da operação e as informações complementares da NF-e."
            >
              <SwitchField
                className="sm:col-span-2"
                control={control}
                name="nfce.enabled"
                label="Emitir NFC-e"
                description="Mostra o botão Emitir NFC-e no fim da venda do PDV e nas vendas presenciais."
                disabled={disabled}
              />
              {nfceOn && (
                <>
                  <SelectField control={control} name="nfce.environment" label="Ambiente" options={environments} disabled={disabled} />
                  <TextField control={control} name="nfce.series" label="Série" inputMode="numeric" disabled={disabled} />
                  <TextField
                    control={control}
                    name="nfce.nextNumberHomologacao"
                    label="Próximo número (homologação)"
                    inputMode="numeric"
                    disabled={disabled}
                  />
                  <TextField
                    control={control}
                    name="nfce.nextNumberProducao"
                    label="Próximo número (produção)"
                    description="A numeração da NFC-e é separada da NF-e."
                    inputMode="numeric"
                    disabled={disabled}
                  />
                  <TextField
                    control={control}
                    name="nfce.cscId"
                    label="Identificador do CSC"
                    description="O código de segurança do contribuinte, gerado no site da SEFAZ do estado."
                    inputMode="numeric"
                    disabled={disabled || clearCsc}
                  />
                  <TextField
                    control={control}
                    name="nfce.csc"
                    label="CSC"
                    type="password"
                    autoComplete="off"
                    placeholder={settings.nfce.cscSet ? 'Guardado (digite para trocar)' : 'Sem CSC: QR code versão 3'}
                    description="Sem CSC, a NFC-e usa o QR code da versão 3 (NT 2025.001), onde a SEFAZ do estado já o aceita."
                    disabled={disabled || clearCsc}
                  />
                  {settings.nfce.cscSet && (
                    <CheckboxField className="sm:col-span-2" control={control} name="nfce.clearCsc" label="Remover o CSC guardado" disabled={disabled} />
                  )}
                  <NfceStations />
                </>
              )}
            </FormSection>
            <FormSection
              title={
                <span className="flex items-center gap-2">
                  NFS-e <EnvironmentBadge environment={settings.nfse.environment} />
                </span>
              }
              description={
                settings.nfse.provider
                  ? `A nota fiscal de serviço das ordens de serviço. Provedor da cidade: ${settings.nfse.provider}.`
                  : 'A nota fiscal de serviço das ordens de serviço.'
              }
            >
              <SwitchField
                className="sm:col-span-2"
                control={control}
                name="nfse.enabled"
                label="Emitir NFS-e"
                description="Mostra o botão Emitir NFS-e nas ordens de serviço."
                disabled={disabled}
              />
              {nfseOn && (
                <>
                  {noHomologation && nfseEnvironment === 'homologacao' && (
                    <FormAlert
                      variant="info"
                      message="A prefeitura da sua cidade não tem ambiente de homologação na ACBr: as NFS-e só podem ser emitidas em produção, com valor fiscal. Escolha Produção para emitir."
                    />
                  )}
                  <SelectField
                    control={control}
                    name="nfse.environment"
                    label="Ambiente"
                    options={nfseOptions}
                    placeholder={noHomologation ? 'Produção' : undefined}
                    description={noHomologation ? 'A prefeitura da cidade não tem ambiente de homologação: só produção.' : undefined}
                    disabled={disabled}
                  />
                  <SelectField
                    control={control}
                    name="nfse.specialRegime"
                    label="Regime especial de tributação"
                    options={SPECIAL_REGIME}
                    disabled={disabled}
                  />
                  <ServiceCodeField
                    control={control}
                    name="nfse.nationalCode"
                    label="Código de tributação nacional padrão"
                    description="Usado quando os serviços da OS não têm código no cadastro."
                    disabled={disabled}
                  />
                  <TextField
                    control={control}
                    name="nfse.municipalCode"
                    label="Código de tributação municipal"
                    description="Se a prefeitura usar um código próprio."
                    disabled={disabled}
                  />
                  <DecimalField
                    control={control}
                    name="nfse.issRate"
                    label="Alíquota do ISS (%)"
                    placeholder="0,00"
                    disabled={disabled}
                  />
                </>
              )}
            </FormSection>
            <PrefectureSection settings={settings} editable={editable} />
          </CardContent>
        </Card>
      </form>
    </Form>
  );
}

export function FiscalPage() {
  const query = useQuery({ queryKey: KEY, queryFn: () => api.get<FiscalSettings>('/fiscal/settings') });
  if (query.isError) return <FormAlert message={errorMessage(query.error)} />;
  if (!query.data) return <Skeleton className="h-96 w-full" />;
  return <FiscalForm settings={query.data} />;
}

/**
 * The PDVs of the desktop app that issue the NFC-e in contingência off-line (11 §14.6): each with a
 * series of its own, registered by the app itself once the certificate is kept on the computer.
 */
function NfceStations() {
  const { can } = useAuth();
  const query = useQuery({ queryKey: ['fiscal', 'nfce-stations'], queryFn: () => api.get<NfceStation[]>('/fiscal/nfce-stations') });
  const stations = query.data ?? [];
  const [discarding, setDiscarding] = useState<NfceStation | null>(null);
  return (
    <div className="space-y-2 sm:col-span-2">
      <Label>Contingência sem internet</Label>
      <p className="text-sm text-muted-foreground">
        O app desktop e o app mobile emitem a NFC-e sem internet com o certificado A1 guardado no aparelho, numa série só do
        PDV, e a enviam à SEFAZ quando a conexão volta. O número de uma nota descartada no PDV é inutilizado automaticamente
        (na lista de inutilizações, em Notas fiscais).
      </p>
      {stations.length === 0 ? (
        <p className="text-sm text-muted-foreground">{query.isLoading ? 'Carregando...' : 'Nenhum PDV com contingência.'}</p>
      ) : (
        <ul className="divide-y rounded-md border text-sm">
          {stations.map((s) => (
            <li key={s.id} className="flex flex-wrap items-center justify-between gap-2 px-3 py-2">
              <span className="font-medium">{s.name}</span>
              <span className="flex flex-wrap items-center gap-2 text-muted-foreground">
                Série {s.series} · próximo nº {s.nextNumber} · visto em {formatDateTime(s.seenAt)}
                {can('fiscal.issue') && (
                  <Button type="button" size="sm" variant="ghost" onClick={() => setDiscarding(s)}>
                    <Ban /> Inutilizar número
                  </Button>
                )}
              </span>
              {!s.available && s.reason && <span className="w-full text-xs text-amber-700 dark:text-amber-400">{s.reason}</span>}
            </li>
          ))}
        </ul>
      )}
      <DiscardDialog station={discarding} onClose={() => setDiscarding(null)} />
    </div>
  );
}

/**
 * A number of the series of a PDV inutilized by hand (POST /fiscal/nfce-stations/{id}/discards, 11
 * §14.6): the one of an NFC-e printed off-line whose request never reached the API, as when the app
 * was erased without the connection. The API refuses a number of a nota it has.
 */
function DiscardDialog({ station, onClose }: { station: NfceStation | null; onClose: () => void }) {
  const queryClient = useQueryClient();
  const [number, setNumber] = useState('');
  const [environment, setEnvironment] = useState<FiscalEnvironment | null>(null);
  const [error, setError] = useState<string | null>(null);
  const chosen = environment ?? station?.environment ?? 'homologacao';
  const close = () => {
    setNumber('');
    setEnvironment(null);
    setError(null);
    onClose();
  };
  const send = useMutation({
    mutationFn: (body: { environment: FiscalEnvironment; number: number }) =>
      api.post<FiscalEvent>(`/fiscal/nfce-stations/${station?.id}/discards`, body),
    onSuccess: (event) => {
      toast.success(event.status === 'registered' ? 'Número inutilizado.' : 'Inutilização enviada à SEFAZ.');
      queryClient.invalidateQueries({ queryKey: ['fiscal', 'nfce-stations'] });
      queryClient.invalidateQueries({ queryKey: ['fiscal-inutilizations'] });
      close();
    },
    onError: (e) => setError(errorMessage(e)),
  });
  const submit = (event: React.FormEvent) => {
    event.preventDefault();
    const { body, problem } = discardBody(chosen, number);
    if (!body) setError(problem ?? null);
    else send.mutate(body);
  };
  return (
    <Dialog open={!!station} onOpenChange={(open) => !open && close()}>
      <DialogContent className="sm:max-w-md">
        <form onSubmit={submit} noValidate className="grid gap-4">
          <DialogHeader>
            <DialogTitle>Inutilizar número do PDV {station?.name}</DialogTitle>
            <DialogDescription>
              O número de uma NFC-e emitida sem internet na série {station?.series} cuja venda não chegou ao sistema (o
              aparelho foi apagado antes de enviar). A inutilização na SEFAZ não pode ser desfeita.
            </DialogDescription>
          </DialogHeader>
          <FormAlert message={error} onClose={() => setError(null)} />
          <div className="grid grid-cols-2 gap-3">
            <div className="space-y-2">
              <Label htmlFor="discard-number">Número</Label>
              <Input
                id="discard-number"
                inputMode="numeric"
                value={number}
                onChange={(event) => setNumber(event.target.value.replace(/\D/g, ''))}
              />
            </div>
            <div className="space-y-2">
              <Label htmlFor="discard-environment">Ambiente</Label>
              <Select value={chosen} onValueChange={(value) => setEnvironment(value as FiscalEnvironment)}>
                <SelectTrigger id="discard-environment" className="w-full min-w-0">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {environments.map((option) => (
                    <SelectItem key={option.value} value={option.value}>
                      {option.label}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={close}>
              Cancelar
            </Button>
            <Button type="submit" disabled={send.isPending}>
              {send.isPending ? <LoaderCircle className="animate-spin" /> : <Ban />} Inutilizar
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
