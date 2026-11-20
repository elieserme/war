import {formatCnpj, initials, roleLabel} from './labels';
import {isMfaCode, passwordSchema, signInSchema} from './schemas';

test('a code of the app has 6 digits; a recovery code, 10 characters with or without the dash', () => {
  expect(isMfaCode('123456', false)).toBe(true);
  expect(isMfaCode('12345', false)).toBe(false);
  expect(isMfaCode('12a456', false)).toBe(false);
  expect(isMfaCode('abcde-12345', true)).toBe(true);
  expect(isMfaCode('abcde12345', true)).toBe(true);
  expect(isMfaCode('abcde-1234', true)).toBe(false);
});

test('the signin needs the e-mail and a password, any password', () => {
  expect(signInSchema.safeParse({email: ' ana@loja.com.br ', password: 'x'}).success).toBe(true);
  expect(signInSchema.safeParse({email: 'ana', password: 'x'}).success).toBe(false);
  expect(signInSchema.safeParse({email: 'ana@loja.com.br', password: ''}).success).toBe(false);
});

test('a new password follows 02 §5.2, special characters included (unlike the template)', () => {
  expect(passwordSchema.safeParse('senha#forte1').success).toBe(true);
  expect(passwordSchema.safeParse('curta1').success).toBe(false);
  expect(passwordSchema.safeParse('semnumeros').success).toBe(false);
});

test('labels', () => {
  expect(roleLabel('stock_keeper')).toBe('Estoquista');
  expect(roleLabel('custom')).toBe('custom');
  expect(formatCnpj('11222333000181')).toBe('11.222.333/0001-81');
  expect(initials('Ana Maria Souza')).toBe('AS');
  expect(initials('')).toBe('?');
});
