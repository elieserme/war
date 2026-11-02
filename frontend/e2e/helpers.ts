import { expect, type Page } from '@playwright/test';

export const EMAIL = process.env.E2E_EMAIL ?? 'dono@frontend.demo';
export const PASSWORD = process.env.E2E_PASSWORD ?? 'demo1234';
export const SHOTS = process.env.E2E_SHOTS;

export async function signIn(page: Page, email = EMAIL, to = '/') {
  await page.goto(to);
  await expect(page).toHaveURL(/\/auth\/signin/);
  await page.getByLabel('E-mail').fill(email);
  await page.getByLabel('Senha', { exact: true }).fill(PASSWORD);
  await page.getByRole('button', { name: 'Entrar', exact: true }).click();
  // The page of signin has an h1 too: wait to leave it
  await expect(page).not.toHaveURL(/\/auth\//, { timeout: 15_000 });
  await expect(page.locator('h1').first()).toBeVisible();
}

/** A valid numeric CPF or CNPJ that nobody uses yet. */
export function randomDocument(length: 11 | 14): string {
  const random = (n: number) => Array.from({ length: n }, () => Math.floor(Math.random() * 10)).join('');
  if (length === 11) {
    const base = random(9);
    const digit = (text: string) => {
      let sum = 0;
      for (let i = 0; i < text.length; i++) sum += Number(text[i]) * (text.length + 1 - i);
      const rest = (sum * 10) % 11;
      return rest === 10 ? 0 : rest;
    };
    const first = base + digit(base);
    return first + digit(first);
  }
  const base = random(8) + '0001';
  const digit = (text: string) => {
    let sum = 0;
    let weight = text.length - 7;
    for (const char of text) {
      sum += Number(char) * weight;
      weight = weight === 2 ? 9 : weight - 1;
    }
    const rest = sum % 11;
    return rest < 2 ? 0 : 11 - rest;
  };
  const first = base + digit(base);
  return first + digit(first);
}
