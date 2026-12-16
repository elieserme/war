import { describe, expect, it } from 'vitest';
import {
  cancelReasonProblem,
  certificateProblem,
  documentTitle,
  certificateState,
  correctionProblem,
  inutilizationBody,
  discardBody,
  discardedBy,
  fiscalBody,
  fiscalValues,
  goesToProduction,
  hasFiles,
  isLive,
  isWaiting,
  type FiscalCertificate,
  type FiscalSettings,
} from './fiscal';

const settings: FiscalSettings = {
  available: true,
  nfe: {
    enabled: true,
    environment: 'homologacao',
    series: 1,
    nextNumberHomologacao: 1,
    nextNumberProducao: 120,
    operationNature: 'Venda de mercadoria',
    cfopInternal: '5102',
    cfopInterstate: '6102',
    additionalInfo: null,
    crt: 1,
  },
  nfce: {
    enabled: true,
    environment: 'homologacao',
    series: 2,
    nextNumberHomologacao: 1,
    nextNumberProducao: 40,
    cscId: 1,
    cscSet: true,
  },
  nfse: {
    enabled: true,
    environment: 'producao',
    nationalCode: '140101',
    municipalCode: null,
    issRate: '2.50',
    specialRegime: 0,
    provider: 'padrao',
    cityEnvironments: ['homologacao', 'producao'],
    cityCredentials: [],
    prefectureCredentialsSet: false,
  },
  certificate: null,
  syncedAt: null,
  missing: ['certificate'],
};

const certificate = (daysLeft: number, expired = false): FiscalCertificate => ({
  subject: 'CN=LOJA A LTDA',
  cnpj: '11222333000181',
  issuer: 'AC',
  serialNumber: '1',
  thumbprint: 'AB',
  validFrom: '2026-01-01T00:00:00Z',
  validUntil: '2027-01-01T00:00:00Z',
  daysLeft,
  expired,
  uploadedAt: null,
});

describe('the fiscal settings form', () => {
  it('shows the numbers as text and the ISS with a comma', () => {
    const values = fiscalValues(settings);
    expect(values.nfe.nextNumberProducao).toBe('120');
    expect(values.nfe.additionalInfo).toBe('');
    expect(values.nfse.issRate).toBe('2,50');
    expect(values.nfse.specialRegime).toBe('0');
  });

  it('sends numbers, the ISS with a point and the code without its dots', () => {
    const values = fiscalValues(settings);
    values.nfse.nationalCode = '14.01.01';
    values.nfse.issRate = '3,5';
    const body = fiscalBody(values);
    expect(body.nfe?.nextNumberProducao).toBe(120);
    expect(body.nfse?.nationalCode).toBe('140101');
    expect(body.nfse?.issRate).toBe('3.5');
    expect(body.nfe?.additionalInfo).toBe('');
    expect(body.confirmProduction).toBe(false);
  });

  it('asks to confirm only a document that goes to production', () => {
    const values = fiscalValues(settings);
    expect(goesToProduction(settings, values)).toEqual([]);
    values.nfe.environment = 'producao';
    expect(goesToProduction(settings, values)).toEqual(['NF-e']);
    values.nfce.environment = 'producao';
    expect(goesToProduction(settings, values)).toEqual(['NF-e', 'NFC-e']);
  });

  it('sends the CSC of the NFC-e only when it changes', () => {
    const values = fiscalValues(settings);
    expect(values.nfce.cscId).toBe('1');
    expect(values.nfce.csc).toBe('');
    expect(fiscalBody(values).nfce).toEqual({
      enabled: true,
      environment: 'homologacao',
      series: 2,
      nextNumberHomologacao: 1,
      nextNumberProducao: 40,
    });
    values.nfce.cscId = '2';
    values.nfce.csc = ' NOVO-CSC ';
    expect(fiscalBody(values).nfce).toMatchObject({ cscId: 2, csc: 'NOVO-CSC' });
    values.nfce.clearCsc = true;
    expect(fiscalBody(values).nfce?.csc).toBe('');
    expect(fiscalBody(values).nfce?.cscId).toBeUndefined();
  });
});

describe('the certificate', () => {
  it('is valid, near its end or expired', () => {
    expect(certificateState(null).label).toBe('Não enviado');
    expect(certificateState(certificate(200)).tone).toBe('success');
    expect(certificateState(certificate(7)).label).toBe('Vence em 7 dias');
    expect(certificateState(certificate(1)).label).toBe('Vence amanhã');
    expect(certificateState(certificate(-2, true)).tone).toBe('destructive');
  });

  it('is a .pfx or .p12 up to 64 KB, with its password', () => {
    expect(certificateProblem(null, 'x')).toMatch(/Escolha/);
    expect(certificateProblem({ name: 'a1.cer', size: 10 }, 'x')).toMatch(/\.pfx/);
    expect(certificateProblem({ name: 'a1.pfx', size: 100_000 }, 'x')).toMatch(/64 KB/);
    expect(certificateProblem({ name: 'A1.PFX', size: 3000 }, '')).toMatch(/senha/);
    expect(certificateProblem({ name: 'a1.p12', size: 3000 }, 'segredo')).toBeNull();
  });
});

describe('the fiscal documents', () => {
  it('waits, blocks a new issue and has files by status', () => {
    expect(isWaiting({ status: 'pending' })).toBe(true);
    expect(isWaiting({ status: 'cancelling' })).toBe(true);
    expect(isWaiting({ status: 'authorized' })).toBe(false);
    expect(isLive({ status: 'authorized' })).toBe(true);
    expect(isLive({ status: 'error' })).toBe(false);
    expect(isLive({ status: 'cancelled' })).toBe(false);
    expect(hasFiles({ status: 'cancelled' })).toBe(true);
    expect(hasFiles({ status: 'pending' })).toBe(false);
  });

  it('names the nota by its number, or by its source before it', () => {
    expect(documentTitle({ kind: 'nfse', number: '101', series: '1', sourceCode: 'OS-7' })).toBe('NFS-e nº 101 (série 1)');
    expect(documentTitle({ kind: 'nfse', number: null, series: null, sourceCode: 'OS-7' })).toBe('NFS-e da OS-7');
  });

  it('asks a reason of 15 to 255 characters to cancel', () => {
    expect(cancelReasonProblem('  curto  ')).toMatch(/15/);
    expect(cancelReasonProblem('x'.repeat(256))).toMatch(/255/);
    expect(cancelReasonProblem('Serviço lançado em duplicidade')).toBeNull();
  });
});

describe('the events of the NF-e', () => {
  it('checks the text of a carta de correção', () => {
    expect(correctionProblem('Curto')).toContain('15');
    expect(correctionProblem('Primeira linha da correção\nsegunda')).toContain('uma linha');
    expect(correctionProblem('Onde se lê Rua A, leia-se Rua B, 50.')).toBeNull();
  });

  it('makes the body of an inutilização', () => {
    const reason = 'Número pulado por falha na emissão';
    expect(inutilizationBody({ model: 'nfe', series: '', start: '3', end: '5', reason })).toEqual({
      body: { model: 'nfe', series: null, start: 3, end: 5, reason },
    });
    expect(inutilizationBody({ model: 'nfce', series: '', start: '3', end: '5', reason }).body?.model).toBe('nfce');
    expect(inutilizationBody({ model: 'nfe', series: '2', start: '7', end: '7', reason }).body?.series).toBe(2);
    expect(inutilizationBody({ model: 'nfe', series: '', start: '5', end: '3', reason }).problem).toContain('menor');
    expect(inutilizationBody({ model: 'nfe', series: '', start: '1', end: '1001', reason }).problem).toContain('1000');
    expect(inutilizationBody({ model: 'nfe', series: '', start: '', end: '3', reason }).problem).toContain('primeiro');
    expect(inutilizationBody({ model: 'nfe', series: '', start: '3', end: '3', reason: 'Curto' }).problem).toContain('15');
  });

  it('tells the inutilização of a number a PDV discarded, and asks one', () => {
    expect(discardedBy({ model: 'nfce', text: 'NFC-e descartada no PDV Caixa 1 sem enviar a venda' })).toBe('Caixa 1');
    expect(discardedBy({ model: 'nfce', text: 'Número pulado por falha na emissão' })).toBeNull();
    expect(discardedBy({ model: 'nfe', text: 'NFC-e descartada no PDV Caixa 1 sem enviar a venda' })).toBeNull();
    expect(discardBody('homologacao', ' 12 ')).toEqual({ body: { environment: 'homologacao', number: 12 } });
    expect(discardBody('producao', '0').problem).toContain('número');
    expect(discardBody('producao', '12a').problem).toContain('número');
  });
});
