import { expect, test } from '@playwright/test';
import { EMAIL, PASSWORD, randomDocument, SHOTS } from './helpers';

const randomCnpj = () => randomDocument(14);

async function signIn(page: import('@playwright/test').Page, email = EMAIL) {
  await page.goto('/');
  await expect(page).toHaveURL(/\/auth\/signin/);
  await page.getByLabel('E-mail').fill(email);
  await page.getByLabel('Senha', { exact: true }).fill(PASSWORD);
  await page.getByRole('button', { name: 'Entrar', exact: true }).click();
}

test('signin opens the dashboard, the menu and the partners list', async ({ page }) => {
  await signIn(page);
  await expect(page.locator('h1', { hasText: 'Dashboard' })).toBeVisible();
  await expect(page.getByText('Faturamento')).toBeVisible();
  await expect(page.getByText('Mais vendidos')).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/dashboard.png`, fullPage: true });

  // The menu of the owner, and the session survives a reload (the refresh token)
  await page.getByRole('button', { name: 'Cadastros' }).click();
  await page.getByRole('link', { name: 'Clientes e fornecedores' }).click();
  await expect(page).toHaveURL(/\/registry\/partners/);
  await expect(page.locator('h1', { hasText: 'Clientes e fornecedores' })).toBeVisible();
  await expect(page.getByText(/de \d+/).first()).toBeVisible();

  // The search goes to the URL
  await page.getByPlaceholder('Nome, documento, e-mail ou código').fill('a');
  await expect(page).toHaveURL(/q=a/);
  await page.getByRole('radio', { name: 'Fornecedores' }).click();
  await expect(page).toHaveURL(/isSupplier=true/);
  await page.reload();
  await expect(page.locator('h1', { hasText: 'Clientes e fornecedores' })).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/partners.png`, fullPage: true });

  // A page that does not exist
  await page.goto('/nao-existe');
  await expect(page.getByText('Página não encontrada')).toBeVisible();

  // Signout
  await page.getByRole('button', { name: 'Menu do usuário' }).click();
  await page.getByRole('menuitem', { name: 'Sair' }).click();
  await expect(page).toHaveURL(/\/auth\/signin/);
});

test('a wrong password shows the error of the API', async ({ page }) => {
  await page.goto('/auth/signin');
  await page.getByLabel('E-mail').fill(EMAIL);
  await page.getByLabel('Senha', { exact: true }).fill('errada123');
  await page.getByRole('button', { name: 'Entrar', exact: true }).click();
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page).toHaveURL(/\/auth\/signin/);
});

test('signup wizard creates the company and opens the dashboard', async ({ page }) => {
  const id = Date.now();
  await page.goto('/auth/signup');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/signup.png`, fullPage: true });

  await page.getByLabel('CNPJ').fill(randomCnpj());
  await page.getByLabel('Razão social').fill(`Empresa Teste ${id} Ltda`);
  await page.getByLabel('Nome fantasia').fill(`Teste ${id}`);
  await page.getByRole('button', { name: 'Continuar' }).click();

  await page.getByLabel('CEP').fill('01310-100');
  await expect(page.getByLabel('Cidade')).toHaveValue(/São Paulo/, { timeout: 15_000 });
  await page.getByLabel('Número').fill('1000');
  await page.getByRole('button', { name: 'Continuar' }).click();

  await page.getByLabel('Seu nome').fill('Pessoa Teste');
  await page.getByLabel('E-mail', { exact: true }).fill(`e2e.${id}@teste.decisao.net`);
  await page.getByLabel('Senha', { exact: true }).fill('senha1234');
  await page.getByLabel('Confirme a senha').fill('senha1234');
  await page.getByRole('checkbox').check();
  await page.getByRole('button', { name: 'Criar conta' }).click();

  await expect(page.locator('h1', { hasText: 'Dashboard' })).toBeVisible({ timeout: 20_000 });
  await expect(page.getByText(`Teste ${id}`).first()).toBeVisible();
});

test('a seller sees only the menu of the role', async ({ page }) => {
  test.skip(!process.env.E2E_SELLER_EMAIL, 'E2E_SELLER_EMAIL not set');
  await signIn(page, process.env.E2E_SELLER_EMAIL);
  await expect(page.locator('h1', { hasText: 'Dashboard' })).toBeVisible();
  const nav = page.getByRole('navigation', { name: 'Menu' });
  await expect(nav.getByText('Relatórios')).toBeVisible();
  await expect(nav.getByText('Compras')).toHaveCount(0);
  await expect(nav.getByText('Vendas')).toBeVisible();
  await page.goto('/purchasing/orders');
  await expect(page.getByText('Sem permissão')).toBeVisible();
});
