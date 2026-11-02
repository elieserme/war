import { describe, expect, it } from 'vitest';
import { formatCnpj, isValidCnpj, normalizeCnpj } from './documents';
import { maskCep, maskCnpj, maskPhone } from './masks';
import { cnpjSchema, newPasswordSchema, passwordSchema, passwordStrength, phoneSchema } from './schemas';

describe('documents', () => {
  it('validates numeric and alphanumeric CNPJs (normalized)', () => {
    expect(isValidCnpj('11222333000181')).toBe(true);
    expect(isValidCnpj('11222333000182')).toBe(false);
    expect(isValidCnpj(normalizeCnpj('12.abc.345/01de-35'))).toBe(true);
    expect(isValidCnpj('00000000000000')).toBe(false);
  });
  it('normalizes and formats', () => {
    expect(normalizeCnpj('12.abc.345/01de-35')).toBe('12ABC34501DE35');
    expect(formatCnpj('11222333000181')).toBe('11.222.333/0001-81');
  });
});

describe('masks', () => {
  it('masks while typing', () => {
    expect(maskCnpj('112223330001')).toBe('11.222.333/0001');
    expect(maskCnpj('11222333000181999')).toBe('11.222.333/0001-81');
    expect(maskCep('01310100')).toBe('01310-100');
    expect(maskPhone('11987654321')).toBe('(11) 98765-4321');
    expect(maskPhone('1133334444')).toBe('(11) 3333-4444');
  });
});

describe('schemas', () => {
  it('follows the password policy of the API', () => {
    expect(passwordSchema.safeParse('abc12345').success).toBe(true);
    expect(passwordSchema.safeParse('abcdefgh').success).toBe(false);
    expect(passwordSchema.safeParse('12345678').success).toBe(false);
    expect(passwordSchema.safeParse('a1').success).toBe(false);
    expect(passwordSchema.safeParse('a1' + 'x'.repeat(127)).success).toBe(false);
  });
  it('refuses a confirmation that differs and a password equal to the email', () => {
    const schema = newPasswordSchema(() => 'ana1@x.com');
    expect(schema.safeParse({ password: 'abc12345', confirmation: 'abc12345' }).success).toBe(true);
    expect(schema.safeParse({ password: 'abc12345', confirmation: 'abc12346' }).success).toBe(false);
    expect(schema.safeParse({ password: 'ana1@x.com', confirmation: 'ana1@x.com' }).success).toBe(false);
  });
  it('rates the strength', () => {
    expect(passwordStrength('')).toBe(0);
    expect(passwordStrength('Abc123!xyzW9')).toBeGreaterThan(passwordStrength('abc12345'));
  });
  it('sends the CNPJ and the phone unmasked', () => {
    expect(cnpjSchema.parse('11.222.333/0001-81')).toBe('11222333000181');
    expect(phoneSchema.safeParse('(11) 98765-4321').success).toBe(true);
    expect(phoneSchema.safeParse('(11) 9876').success).toBe(false);
    expect(phoneSchema.safeParse('').success).toBe(true);
  });
});
