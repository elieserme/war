import { expect, it, vi } from 'vitest';
import { eligible, operationId, validity } from './fiscal-next';
import { receipt } from './fiscal-receipt';

const series = { id: 's', model: 65, series: 1, environment: 'homologation' };
const slot = { number: 3, year: 2026, status: 'reserved', documentId: 'doc' };
it('restricts invalidation to known central reservations', () => {
  expect(eligible(series, slot)).toBe(true);
  expect(eligible(series, { ...slot, status: 'abandoned' })).toBe(true);
  expect(eligible({ ...series, terminalId: 'terminal' }, slot)).toBe(false);
  expect(eligible({ ...series, environment: 'production' }, slot)).toBe(false);
  expect(eligible(series, { ...slot, documentId: null })).toBe(false);
  expect(eligible(series, { ...slot, status: 'pending' })).toBe(false);
});
it('uses UUID v7 for each new request', () => {
  const id = operationId();
  expect(id).toMatch(
    /^[a-f0-9]{8}-[a-f0-9]{4}-7[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/,
  );
  expect(id).not.toBe(operationId());
});
it('warns exactly at 30 days and expires at the deadline', () => {
  const end = new Date(30 * 86400000).toISOString();
  expect(validity(end, -1)).toContain('válido');
  expect(validity(end, 0)).toContain('30 dias');
  expect(validity(end, Date.parse(end))).toContain('vencido');
  expect(validity()).toContain('sem cadastro');
});
const xml =
  '<NFe xmlns="http://www.portalfiscal.inf.br/nfe"><infNFe Id="NFe123"><ide><mod>65</mod><tpAmb>2</tpAmb></ide><det><prod><xProd>PAO FRANCES</xProd></prod></det></infNFe><infNFeSupl><qrCode>teste</qrCode></infNFeSupl></NFe>';
it('refuses mismatched keys and production XML', async () => {
  await expect(receipt(xml, 'p', '456')).rejects.toThrow();
  await expect(
    receipt(xml.replace('>2<', '>1<'), 'p', '123'),
  ).rejects.toThrow();
});

vi.mock('qrcode', () => ({
  default: { toDataURL: async (value: string) => 'qr-' + value },
}));
it('prints archived item descriptions and the original QR payload', async () => {
  const data = await receipt(xml, 'p', '123');
  expect(data.items[0][0]).toBe('PAO FRANCES');
  expect(data.qr).toBe('qr-teste');
});
