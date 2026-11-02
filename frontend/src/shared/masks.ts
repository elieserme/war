/** Masks applied while typing (the value sent to the API is unmasked: see schemas.ts). */
import { normalizeCnpj } from './documents';

/** 12.ABC.345/01DE-35 as it is typed (letters allowed in the first 12 positions, 01 §5.3). */
export function maskCnpj(text: string): string {
  const value = normalizeCnpj(text).slice(0, 14);
  const parts = [value.slice(0, 2), value.slice(2, 5), value.slice(5, 8), value.slice(8, 12), value.slice(12, 14)];
  let out = parts[0];
  if (parts[1]) out += `.${parts[1]}`;
  if (parts[2]) out += `.${parts[2]}`;
  if (parts[3]) out += `/${parts[3]}`;
  if (parts[4]) out += `-${parts[4]}`;
  return out;
}

export function maskCep(text: string): string {
  const value = text.replace(/\D/g, '').slice(0, 8);
  return value.length > 5 ? `${value.slice(0, 5)}-${value.slice(5)}` : value;
}

/** (11) 99999-8888 or (11) 3333-4444. */
export function maskPhone(text: string): string {
  const value = text.replace(/\D/g, '').slice(0, 11);
  if (value.length <= 2) return value ? `(${value}` : '';
  const area = `(${value.slice(0, 2)}) `;
  const rest = value.slice(2);
  if (rest.length <= 4) return area + rest;
  const split = value.length === 11 ? 5 : 4;
  return `${area}${rest.slice(0, split)}-${rest.slice(split)}`;
}

/** 123.456.789-09 as it is typed. */
export function maskCpf(text: string): string {
  const value = text.replace(/\D/g, '').slice(0, 11);
  const parts = [value.slice(0, 3), value.slice(3, 6), value.slice(6, 9), value.slice(9, 11)];
  let out = parts[0];
  if (parts[1]) out += `.${parts[1]}`;
  if (parts[2]) out += `.${parts[2]}`;
  if (parts[3]) out += `-${parts[3]}`;
  return out;
}
