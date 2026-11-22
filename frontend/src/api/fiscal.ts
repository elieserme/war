/**
 * The fiscal settings (11 §3): the types of /fiscal, the labels, what is missing to issue, and the
 * form of Configurações › Fiscal (its values and the body of PUT /fiscal/settings).
 */
import type { Schema } from './types';

export type FiscalSettings = Schema<'FiscalSettings'>;
export type FiscalCertificate = Schema<'FiscalCertificate'>;
export type FiscalSettingsInput = Schema<'FiscalSettingsInput'>;
export type FiscalEnvironment = FiscalSettings['nfe']['environment'];
export type FiscalMissing = FiscalSettings['missing'][number];

export const ENVIRONMENT_LABEL: Record<FiscalEnvironment, string> = {
  homologacao: 'Homologação (testes, sem valor fiscal)',
  producao: 'Produção',
};

/** regEspTrib of the NFS-e (Padrão Nacional). */
export const SPECIAL_REGIME: { value: string; label: string }[] = [
  { value: '0', label: 'Nenhum' },
  { value: '1', label: 'Ato cooperado (cooperativa)' },
  { value: '2', label: 'Estimativa' },
  { value: '3', label: 'Microempresa municipal' },
  { value: '4', label: 'Notário ou registrador' },
  { value: '5', label: 'Profissional autônomo' },
  { value: '6', label: 'Sociedade de profissionais' },
];

/** What is missing to issue, and where it is fixed (the company or this page). */
export const MISSING: Record<FiscalMissing, { text: string; company?: boolean }> = {
  email: { text: 'O e-mail da empresa.', company: true },
  address: { text: 'O endereço completo da empresa, com a cidade.', company: true },
  stateRegistration: { text: 'A inscrição estadual, para a NF-e.', company: true },
  taxRegime: { text: 'A NF-e é emitida, por ora, só para o Simples Nacional e o MEI.', company: true },
  municipalRegistration: { text: 'A inscrição municipal, para a NFS-e.', company: true },
  nationalCode: { text: 'O código de tributação nacional do serviço, para a NFS-e.' },
  city: { text: 'A cidade da empresa não emite NFS-e pela ACBr API.' },
  prefectureCredentials: { text: 'O login da prefeitura, que a cidade pede para a NFS-e.' },
  certificate: { text: 'O certificado digital A1 da empresa.' },
  certificateExpired: { text: 'O certificado digital venceu: envie um novo.' },
};

/** The state of the certificate, for its badge. */
export function certificateState(certificate: FiscalCertificate | null): {
  tone: 'success' | 'warning' | 'destructive' | 'secondary';
  label: string;
} {
  if (!certificate) return { tone: 'secondary', label: 'Não enviado' };
  if (certificate.expired) return { tone: 'destructive', label: 'Vencido' };
  if (certificate.daysLeft <= 30) {
    const days = certificate.daysLeft;
    return { tone: 'warning', label: days <= 0 ? 'Vence hoje' : days === 1 ? 'Vence amanhã' : `Vence em ${days} dias` };
  }
  return { tone: 'success', label: 'Válido' };
}

export interface FiscalValues {
  nfe: {
    enabled: boolean;
    environment: FiscalEnvironment;
    series: string;
    nextNumberHomologacao: string;
    nextNumberProducao: string;
    operationNature: string;
    cfopInternal: string;
    cfopInterstate: string;
    additionalInfo: string;
  };
  nfse: {
    enabled: boolean;
    environment: FiscalEnvironment;
    nationalCode: string;
    municipalCode: string;
    issRate: string;
    specialRegime: string;
  };
}

/** The form of the settings: numbers as text, the decimal comma of the ISS. */
export function fiscalValues(s: FiscalSettings): FiscalValues {
  return {
    nfe: {
      enabled: s.nfe.enabled,
      environment: s.nfe.environment,
      series: String(s.nfe.series),
      nextNumberHomologacao: String(s.nfe.nextNumberHomologacao),
      nextNumberProducao: String(s.nfe.nextNumberProducao),
      operationNature: s.nfe.operationNature,
      cfopInternal: s.nfe.cfopInternal,
      cfopInterstate: s.nfe.cfopInterstate,
      additionalInfo: s.nfe.additionalInfo ?? '',
    },
    nfse: {
      enabled: s.nfse.enabled,
      environment: s.nfse.environment,
      nationalCode: s.nfse.nationalCode ?? '',
      municipalCode: s.nfse.municipalCode ?? '',
      issRate: s.nfse.issRate ? s.nfse.issRate.replace('.', ',') : '',
      specialRegime: String(s.nfse.specialRegime),
    },
  };
}

/** The body of PUT /fiscal/settings; confirmProduction when a document goes to production. */
export function fiscalBody(values: FiscalValues, confirmProduction = false): FiscalSettingsInput {
  const n = values.nfe;
  const s = values.nfse;
  return {
    nfe: {
      enabled: n.enabled,
      environment: n.environment,
      series: Number(n.series),
      nextNumberHomologacao: Number(n.nextNumberHomologacao),
      nextNumberProducao: Number(n.nextNumberProducao),
      operationNature: n.operationNature.trim(),
      cfopInternal: n.cfopInternal.trim(),
      cfopInterstate: n.cfopInterstate.trim(),
      // '' clears it: null keeps the value in the API
      additionalInfo: n.additionalInfo.trim(),
    },
    nfse: {
      enabled: s.enabled,
      environment: s.environment,
      nationalCode: s.nationalCode.replace(/\D/g, ''),
      municipalCode: s.municipalCode.trim(),
      issRate: s.issRate.trim() ? s.issRate.trim().replace(',', '.') : null,
      specialRegime: Number(s.specialRegime),
    },
    confirmProduction,
  };
}

/** A document that goes from homologação to produção with these values. */
export function goesToProduction(saved: FiscalSettings, values: FiscalValues): string[] {
  const out: string[] = [];
  if (values.nfe.environment === 'producao' && saved.nfe.environment !== 'producao') out.push('NF-e');
  if (values.nfse.environment === 'producao' && saved.nfse.environment !== 'producao') out.push('NFS-e');
  return out;
}

/** The checks of the certificate before it is sent (the API checks again). */
export function certificateProblem(file: Pick<File, 'name' | 'size'> | null, password: string): string | null {
  if (!file) return 'Escolha o arquivo do certificado (.pfx ou .p12).';
  if (!/\.(pfx|p12)$/i.test(file.name)) return 'O certificado A1 é um arquivo .pfx ou .p12.';
  if (file.size === 0 || file.size > 64 * 1024) return 'O arquivo do certificado tem até 64 KB.';
  if (!password) return 'Informe a senha do certificado.';
  return null;
}
