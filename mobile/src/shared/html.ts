import {formatDocument} from './format';

/** Escapes HTML special characters (including single quotes for attribute safety). */
export function escapeHtml(text: unknown): string {
  return String(text ?? '')
    .split('&')
    .join('&amp;')
    .split('<')
    .join('&lt;')
    .split('>')
    .join('&gt;')
    .split('"')
    .join('&quot;')
    .split("'")
    .join('&#39;');
}

/** Prefixes a CPF/CNPJ with its document type label for printable receipts. */
export function documentLabel(document: string | null | undefined): string {
  if (!document) return '';
  return document.replace(/[^0-9A-Za-z]/g, '').length === 11
    ? `CPF ${formatDocument(document)}`
    : `CNPJ ${formatDocument(document)}`;
}
