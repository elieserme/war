import { createHmac } from 'node:crypto';
import { expect, test, type Page } from '@playwright/test';
import { PASSWORD, randomDocument, SHOTS } from './helpers';

/**
 * Verificação em duas etapas (02 §5.6): a new owner turns it on in Minha conta > Segurança with
 * the QR code's key and a code, keeps the recovery codes, then signs in with the password and a
 * code, and once with a recovery code; and turns it off. A company of its own, so the other
 * tests keep signing in with the password alone.
 */

/** The TOTP code of the base32 secret now (RFC 6238: SHA-1, 6 digits, 30 s). */
function totp(secret: string, offset = 0): string {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = '';
  for (const char of secret.replace(/[\s=]/g, '').toUpperCase()) bits += alphabet.indexOf(char).toString(2).padStart(5, '0');
  const key = Buffer.from(bits.match(/.{8}/g)!.map((byte) => parseInt(byte, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30_000) + offset));
  const hmac = createHmac('sha1', key).update(counter).digest();
  const at = hmac[hmac.length - 1] & 0xf;
  return String((hmac.readUInt32BE(at) & 0x7fffffff) % 1_000_000).padStart(6, '0');
}

async function signInWithPassword(page: Page, email: string) {
  await page.goto('/auth/signin');
  await page.getByLabel('E-mail').fill(email);
  await page.getByLabel('Senha', { exact: true }).fill(PASSWORD);
  await page.getByRole('button', { name: 'Entrar', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Verificação em duas etapas' })).toBeVisible();
}

test('a user turns on the second factor and signs in with it', async ({ page, request }) => {
  const email = `mfa-${Date.now()}@frontend-e2e.com.br`;
  const signup = await request.post('/api/v1/auth/signup', {
    data: {
      user: { name: 'Dona MFA', email, password: PASSWORD, phone: '11999998888', acceptTerms: true },
      company: { cnpj: randomDocument(14), legalName: 'Loja MFA LTDA', tradeName: 'Loja MFA', taxRegime: 'simples_nacional' },
    },
  });
  expect(signup.status()).toBe(201);

  // The password alone, then Segurança
  await page.goto('/auth/signin');
  await page.getByLabel('E-mail').fill(email);
  await page.getByLabel('Senha', { exact: true }).fill(PASSWORD);
  await page.getByRole('button', { name: 'Entrar', exact: true }).click();
  await expect(page).not.toHaveURL(/\/auth\//, { timeout: 15_000 });
  await page.goto('/account/security');
  await page.getByRole('button', { name: 'Ativar' }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByRole('img', { name: /QR code/ })).toBeVisible();
  const secret = (await dialog.locator('.select-all').innerText()).replace(/\s/g, '');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/mfa-setup.png` });
  await dialog.getByLabel('Código do aplicativo').fill(totp(secret));
  await dialog.getByRole('button', { name: 'Ativar' }).click();

  // The recovery codes, shown once
  await expect(dialog.getByRole('heading', { name: 'Guarde os códigos de recuperação' })).toBeVisible();
  const codes = await dialog.getByRole('list', { name: 'Códigos de recuperação' }).getByRole('listitem').allInnerTexts();
  expect(codes).toHaveLength(10);
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/mfa-codes.png` });
  await expect(dialog.getByRole('button', { name: 'Concluir' })).toBeDisabled();
  await dialog.getByText('Guardei os códigos em lugar seguro').click();
  await dialog.getByRole('button', { name: 'Concluir' }).click();
  await expect(page.getByText('Ativa', { exact: true })).toBeVisible();
  await expect(page.getByText('Restam 10 códigos de recuperação.')).toBeVisible();

  // Signing in asks for the code: a wrong one, then the next step's (the setup took this one)
  await page.context().clearCookies();
  await page.evaluate(() => {
    localStorage.clear();
    sessionStorage.clear();
  });
  await signInWithPassword(page, email);
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/mfa-signin.png` });
  await page.getByLabel('Código do aplicativo').fill('000000');
  await page.getByRole('button', { name: 'Confirmar' }).click();
  await expect(page.getByText(/Código inválido ou já usado/)).toBeVisible();
  await page.getByLabel('Código do aplicativo').fill(totp(secret, 1));
  await page.getByRole('button', { name: 'Confirmar' }).click();
  await expect(page).not.toHaveURL(/\/auth\//, { timeout: 15_000 });

  // With a recovery code
  await page.evaluate(() => {
    localStorage.clear();
    sessionStorage.clear();
  });
  await signInWithPassword(page, email);
  await page.getByRole('button', { name: /usar um código de recuperação/ }).click();
  await page.getByLabel('Código de recuperação').fill(codes[0]);
  await page.getByRole('button', { name: 'Confirmar' }).click();
  await expect(page).not.toHaveURL(/\/auth\//, { timeout: 15_000 });

  // Off with another recovery code
  await page.goto('/account/security');
  await expect(page.getByText('Restam 9 códigos de recuperação.')).toBeVisible();
  await page.getByRole('button', { name: 'Desativar' }).click();
  await page.getByRole('dialog').getByLabel('Código do aplicativo ou de recuperação').fill(codes[1]);
  await page.getByRole('dialog').getByRole('button', { name: 'Desativar' }).click();
  await expect(page.getByRole('button', { name: 'Ativar' })).toBeVisible();
});
