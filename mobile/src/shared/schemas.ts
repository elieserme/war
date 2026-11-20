/**
 * zod schemas of the fields the API validates the same way (the web's src/shared/schemas.ts):
 * the forms check them before sending, and a 422 of the API still shows its message. They replace
 * the regex of the template, which refused special characters in the password (07 §2.2).
 */
import {z} from 'zod';

/** 02 §5.2: 8 to 128 characters, at least a letter and a number. */
export const PASSWORD_MIN = 8;
export const PASSWORD_MAX = 128;

export const passwordSchema = z
  .string()
  .min(PASSWORD_MIN, `A senha precisa de pelo menos ${PASSWORD_MIN} caracteres.`)
  .max(PASSWORD_MAX, `A senha pode ter no máximo ${PASSWORD_MAX} caracteres.`)
  .regex(/\p{L}/u, 'A senha precisa de ao menos uma letra.')
  .regex(/\d/, 'A senha precisa de ao menos um número.');

export const emailSchema = z.string().trim().min(1, 'Informe o e-mail.').email('E-mail inválido.');

/** The signin checks only that both are there: the rules of a password are for a new one. */
export const signInSchema = z.object({
  email: emailSchema,
  password: z.string().min(1, 'Informe a senha.'),
});

/** A code of the authenticator app (6 digits) or a recovery code (10 characters, with or without the dash). */
export function isMfaCode(code: string, recovery: boolean): boolean {
  return recovery ? code.replace(/[\s-]/g, '').length === 10 : /^\d{6}$/.test(code.replace(/\s/g, ''));
}
