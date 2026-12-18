export interface Slot {
  number: number;
  year: number | null;
  documentId: string | null;
  status: string;
}
export interface Series {
  id: string;
  model: number;
  series: number;
  terminalId?: string;
  environment: string;
}
export function eligible(series: Series, slot: Slot) {
  return (
    series.model === 65 &&
    series.environment === 'homologation' &&
    !series.terminalId &&
    !!slot.documentId &&
    !!slot.year &&
    ['reserved', 'abandoned'].includes(slot.status)
  );
}
export function operationId() {
  const stamp = Date.now().toString(16).padStart(12, '0');
  return (
    stamp.slice(0, 8) +
    '-' +
    stamp.slice(8) +
    '-7' +
    crypto.randomUUID().slice(15)
  );
}
export function validity(end?: string, now = Date.now()) {
  if (!end) return 'A1 sem cadastro';
  const remaining = Date.parse(end) - now;
  if (!Number.isFinite(remaining)) return 'Validade desconhecida';
  if (remaining <= 0) return 'A1 vencido';
  const days = Math.ceil(remaining / 86400000);
  return days <= 30
    ? 'Atenção · A1 vence em ' + days + (days === 1 ? ' dia' : ' dias')
    : 'A1 válido até ' + new Date(end).toLocaleDateString('pt-BR');
}
