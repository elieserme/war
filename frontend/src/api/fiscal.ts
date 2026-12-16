/**
 * The fiscal settings (11 §3): the types of /fiscal, the labels, what is missing to issue, and the
 * form of Configurações › Fiscal (its values and the body of PUT /fiscal/settings); the documents
 * issued (their labels and what can be done with each).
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
  stateRegistration: { text: 'A inscrição estadual, para a NF-e e a NFC-e.', company: true },
  taxRegime: { text: 'A NF-e e a NFC-e são emitidas, por ora, só para o Simples Nacional e o MEI.', company: true },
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
  nfce: {
    enabled: boolean;
    environment: FiscalEnvironment;
    series: string;
    nextNumberHomologacao: string;
    nextNumberProducao: string;
    /** The id of the CSC; '' with no CSC (the QR code of version 3). */
    cscId: string;
    /** A new CSC; '' keeps the saved one. */
    csc: string;
    /** Removes the saved CSC (the QR code of version 3). */
    clearCsc: boolean;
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
    nfce: {
      enabled: s.nfce.enabled,
      environment: s.nfce.environment,
      series: String(s.nfce.series),
      nextNumberHomologacao: String(s.nfce.nextNumberHomologacao),
      nextNumberProducao: String(s.nfce.nextNumberProducao),
      cscId: s.nfce.cscId === null ? '' : String(s.nfce.cscId),
      csc: '',
      clearCsc: false,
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
  const c = values.nfce;
  // The CSC goes only when changed: a new one (with its id), or removed
  const csc = c.clearCsc ? { csc: '' } : c.csc.trim() ? { cscId: Number(c.cscId), csc: c.csc.trim() } : {};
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
    nfce: {
      enabled: c.enabled,
      environment: c.environment,
      series: Number(c.series),
      nextNumberHomologacao: Number(c.nextNumberHomologacao),
      nextNumberProducao: Number(c.nextNumberProducao),
      ...csc,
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
  if (values.nfce.environment === 'producao' && saved.nfce.environment !== 'producao') out.push('NFC-e');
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

// ---- the fiscal documents (11 §4)

export type FiscalDocument = Schema<'FiscalDocument'>;
/** A PDV of the desktop app that issues the NFC-e in contingência off-line (11 §14.6). */
export type NfceStation = Schema<'NFCeStation'>;
export type FiscalDocumentStatus = FiscalDocument['status'];
export type FiscalFile = Schema<'FiscalFile'>;

export const DOCUMENT_STATUS_LABEL: Record<FiscalDocumentStatus, string> = {
  pending: 'Processando',
  authorized: 'Autorizada',
  rejected: 'Rejeitada',
  error: 'Com erro',
  cancelling: 'Cancelando',
  cancelled: 'Cancelada',
  denied: 'Denegada',
};

export const DOCUMENT_STATUS_VARIANT: Record<FiscalDocumentStatus, 'warning' | 'success' | 'danger' | 'secondary'> = {
  pending: 'warning',
  authorized: 'success',
  rejected: 'danger',
  error: 'danger',
  cancelling: 'warning',
  cancelled: 'secondary',
  denied: 'danger',
};

export const KIND_LABEL: Record<FiscalDocument['kind'], string> = { nfe: 'NF-e', nfce: 'NFC-e', nfse: 'NFS-e' };

/** Still waiting for the SEFAZ or the prefecture: the screen asks again. */
export const isWaiting = (d: Pick<FiscalDocument, 'status'>) => d.status === 'pending' || d.status === 'cancelling';

/** The channels of a sale that take an NFC-e: the buyer is present (11 §14). */
export const NFCE_CHANNELS: readonly string[] = ['counter', 'pos', 'mobile', 'desktop', 'field'];

/** Blocks a new issue of the same source (uq_fiscal_document_source). */
export const isLive = (d: Pick<FiscalDocument, 'status'>) => isWaiting(d) || d.status === 'authorized';

/** The PDF and the XML exist once authorized. */
export const hasFiles = (d: Pick<FiscalDocument, 'status'>) =>
  d.status === 'authorized' || d.status === 'cancelling' || d.status === 'cancelled';

/** The reason of a cancellation: 15 to 255 characters. */
export function cancelReasonProblem(reason: string): string | null {
  const size = reason.trim().length;
  if (size < 15) return 'O motivo precisa de pelo menos 15 caracteres.';
  if (size > 255) return 'O motivo tem no máximo 255 caracteres.';
  return null;
}

/** "NFS-e nº 101 (série 1)" or, before the number, the source. */
export const documentTitle = (d: Pick<FiscalDocument, 'kind' | 'number' | 'series' | 'sourceCode'>) =>
  d.number ? `${KIND_LABEL[d.kind]} nº ${d.number}${d.series ? ` (série ${d.series})` : ''}` : `${KIND_LABEL[d.kind]} da ${d.sourceCode}`;

// ---- the events of the NF-e (11 §11.4)

export type FiscalEvent = Schema<'FiscalEvent'>;

export const EVENT_STATUS_LABEL: Record<FiscalEvent['status'], string> = {
  pending: 'Processando',
  registered: 'Registrada',
  rejected: 'Rejeitada',
  error: 'Com erro',
};

export const EVENT_STATUS_VARIANT: Record<FiscalEvent['status'], 'warning' | 'success' | 'danger'> = {
  pending: 'warning',
  registered: 'success',
  rejected: 'danger',
  error: 'danger',
};

/** The text of a carta de correção: 15 to 1000 characters, in one line. */
export function correctionProblem(text: string): string | null {
  const size = text.trim().length;
  if (size < 15) return 'A correção precisa de pelo menos 15 caracteres.';
  if (size > 1000) return 'A correção tem no máximo 1000 caracteres.';
  if (/[\r\n\t]/.test(text.trim())) return 'A correção é uma linha só, sem quebras.';
  return null;
}

export interface InutilizationValues {
  /** The numbering: of the NF-e or of the NFC-e. */
  model: 'nfe' | 'nfce';
  series: string;
  start: string;
  end: string;
  reason: string;
}

/**
 * The PDV of an inutilização made by itself (11 §14.6): the number of an NFC-e printed off-line
 * whose sale the desktop or the mobile app discarded, with the reason the API writes; null for one
 * asked here.
 */
export function discardedBy(event: Pick<FiscalEvent, 'model' | 'text'>): string | null {
  if (event.model !== 'nfce') return null;
  return /^NFC-e descartada no PDV (.+) sem enviar a venda$/.exec(event.text)?.[1] ?? null;
}

/** The body of POST /fiscal/nfce-stations/{id}/discards: a number of the series of the PDV, or the problem. */
export function discardBody(
  environment: FiscalEnvironment,
  number: string,
): { body?: { environment: FiscalEnvironment; number: number }; problem?: string } {
  const value = /^\d+$/.test(number.trim()) ? Number(number.trim()) : NaN;
  if (Number.isNaN(value) || value < 1 || value > 999_999_999) return { problem: 'Informe o número da NFC-e (de 1 a 999999999).' };
  return { body: { environment, number: value } };
}

/** The body of POST /fiscal/inutilizations, or the problem of the values. */
export function inutilizationBody(values: InutilizationValues): {
  body?: { model: 'nfe' | 'nfce'; series: number | null; start: number; end: number; reason: string };
  problem?: string;
} {
  const whole = (text: string) => (/^\d+$/.test(text.trim()) ? Number(text.trim()) : NaN);
  const series = values.series.trim() === '' ? null : whole(values.series);
  const start = whole(values.start);
  const end = whole(values.end);
  if (series !== null && (Number.isNaN(series) || series > 999)) return { problem: 'A série vai de 0 a 999.' };
  if (Number.isNaN(start) || start < 1) return { problem: 'Informe o primeiro número.' };
  if (Number.isNaN(end) || end < start) return { problem: 'O último número não pode ser menor que o primeiro.' };
  if (end - start >= 1000) return { problem: 'No máximo 1000 números de uma vez.' };
  const problem = cancelReasonProblem(values.reason);
  if (problem) return { problem };
  return { body: { model: values.model, series, start, end, reason: values.reason.trim() } };
}
