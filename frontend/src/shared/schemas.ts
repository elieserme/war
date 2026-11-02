/**
 * zod schemas of the fields the API validates the same way (06 §3.6): the forms check them
 * before sending, and a 422 of the API still lands on the field (setFieldErrors).
 */
import { z } from 'zod';
import { isValidCnpj, normalizeCnpj } from './documents';

/** 02 §5.2: 8 to 128 characters, at least a letter and a number. */
export const PASSWORD_MIN = 8;
export const PASSWORD_MAX = 128;

export const passwordSchema = z
  .string()
  .min(PASSWORD_MIN, `A senha precisa de pelo menos ${PASSWORD_MIN} caracteres.`)
  .max(PASSWORD_MAX, `A senha pode ter no máximo ${PASSWORD_MAX} caracteres.`)
  .regex(/\p{L}/u, 'A senha precisa de ao menos uma letra.')
  .regex(/\d/, 'A senha precisa de ao menos um número.');

/** The strength shown under a new password: 0 (weak) to 4 (strong). */
export function passwordStrength(password: string): number {
  if (!passwordSchema.safeParse(password).success) return password ? 1 : 0;
  let score = 2;
  if (password.length >= 12) score++;
  if (/[^\p{L}\d]/u.test(password) && /\p{Lu}/u.test(password) && /\p{Ll}/u.test(password)) score++;
  return Math.min(score, 4);
}

export const emailSchema = z.string().trim().min(1, 'Informe o e-mail.').email('E-mail inválido.');

export const cnpjSchema = z
  .string()
  .transform(normalizeCnpj)
  .refine(isValidCnpj, 'CNPJ inválido.');

export const digits = (value: string) => value.replace(/\D/g, '');

export const cepSchema = z
  .string()
  .transform(digits)
  .refine((value) => value.length === 8, 'CEP inválido.');

/** Phone with area code: 10 or 11 digits; empty is allowed. */
export const phoneSchema = z
  .string()
  .transform(digits)
  .refine((value) => value === '' || value.length === 10 || value.length === 11, 'Telefone inválido.');

/** A new password and its confirmation, different from the e-mail (02 §5.2). */
export function newPasswordSchema(email?: () => string | undefined) {
  return z
    .object({ password: passwordSchema, confirmation: z.string() })
    .refine((value) => value.password === value.confirmation, {
      message: 'As senhas não conferem.',
      path: ['confirmation'],
    })
    .refine((value) => !email?.() || value.password.toLowerCase() !== email()?.trim().toLowerCase(), {
      message: 'A senha não pode ser igual ao e-mail.',
      path: ['password'],
    });
}
