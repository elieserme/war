import { expect, test } from '@playwright/test';
import { SHOTS, signIn } from './helpers';

const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64');

test('reports: sales by payment method, CSV and PDF; DRE of a month', async ({ page }) => {
  await signIn(page, undefined, '/reports');
  await expect(page).toHaveURL(/\/reports$/);
  await expect(page.getByRole('heading', { name: 'Vendas e serviços' })).toBeVisible();
  await expect(page.getByRole('link', { name: /DRE simplificado/ })).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/reports.png`, fullPage: true });

  await page.getByRole('link', { name: /^Vendas Totais|^Vendas/ }).first().click();
  await expect(page).toHaveURL(/\/reports\/sales$/);
  const result = page.getByTestId('report-result');
  await expect(result.getByRole('row').first()).toBeVisible();

  await page.getByRole('combobox', { name: 'Agrupar por' }).click();
  await page.getByRole('option', { name: 'Forma de pagamento' }).click();
  await page.getByRole('button', { name: 'Gerar' }).click();
  await expect(page).toHaveURL(/groupBy=payment_method/);
  await expect(result.getByRole('row', { name: /Dinheiro/ })).toBeVisible();
  await expect(result.locator('tfoot')).toContainText('Total');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/report-sales.png`, fullPage: true });

  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Exportar CSV' }).click();
  expect((await download).suggestedFilename()).toMatch(/\.csv$/);

  // The PDF opens in a new tab (headless Chromium saves it instead): the API made it
  const pdf = page.waitForResponse((response) => /\/reports\/sales\?.*format=pdf/.test(response.url()));
  const popup = page.waitForEvent('popup');
  await page.getByRole('button', { name: 'Baixar PDF' }).click();
  const response = await pdf;
  expect(response.status()).toBe(200);
  expect(response.headers()['content-type']).toContain('application/pdf');
  await (await popup).close();

  await page.goto('/reports/dre?month=2026-10');
  await expect(result.getByRole('row', { name: /Receita bruta/ })).toBeVisible();
  await expect(page.getByText('Período: 01/10/2026 a 31/10/2026')).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/report-dre.png`, fullPage: true });
});

test('a required filter left blank asks for it', async ({ page }) => {
  await signIn(page, undefined, '/reports/aging');
  await expect(page.getByText('Preencha Tipo e clique em Gerar.')).toBeVisible();
  await page.getByRole('combobox', { name: 'Tipo' }).click();
  await page.getByRole('option', { name: 'A receber' }).click();
  await page.getByRole('button', { name: 'Gerar' }).click();
  await expect(page.getByTestId('report-result')).toBeVisible();
});

test('my account: profile, wrong password, sessions', async ({ page }) => {
  await signIn(page, undefined, '/account/profile');
  const phone = page.getByLabel('Celular');
  await phone.fill('11987650000');
  await page.getByRole('button', { name: 'Salvar' }).click();
  await expect(page.getByText('Perfil atualizado.')).toBeVisible();

  // The photo is shown: the image of the storage loads (radix renders the img only then)
  await page.getByLabel('Foto').setInputFiles({ name: 'foto.png', mimeType: 'image/png', buffer: PNG });
  await expect(page.getByText('Foto atualizada.')).toBeVisible({ timeout: 20_000 });
  await expect(page.locator('img[data-slot="avatar-image"]').first()).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/profile.png`, fullPage: true });
  await page.getByRole('button', { name: 'Remover', exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Remover' }).click();
  await expect(page.getByText('Foto removida.')).toBeVisible();

  await page.goto('/account/security');
  await page.getByLabel('Senha atual').fill('errada123');
  await page.getByLabel('Nova senha', { exact: true }).fill('OutraSenha#2026');
  await page.getByLabel('Confirme a nova senha').fill('OutraSenha#2026');
  await page.getByRole('button', { name: 'Trocar senha' }).click();
  await expect(page.getByText('Senha atual incorreta.')).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/security.png`, fullPage: true });

  await page.goto('/account/sessions');
  await expect(page.getByTestId('session').filter({ hasText: 'Este aparelho' })).toHaveCount(1);
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/sessions.png`, fullPage: true });
});

test('registers: cost center and financial account, new, edit, delete', async ({ page }) => {
  const name = `Centro E2E ${Date.now()}`;
  await signIn(page, undefined, '/registry/cost-centers');
  await page.getByRole('button', { name: 'Novo centro de custo' }).click();
  await page.getByRole('dialog').getByLabel('Código').fill('E2E');
  await page.getByRole('dialog').getByLabel('Nome').fill(name);
  await page.getByRole('dialog').getByRole('button', { name: 'Salvar' }).click();
  await expect(page.getByText('Centro de custo criado.')).toBeVisible();
  await page.getByRole('row', { name: new RegExp(name) }).click();
  await page.getByRole('dialog').getByLabel('Nome').fill(`${name} (editado)`);
  await page.getByRole('dialog').getByRole('button', { name: 'Salvar' }).click();
  await expect(page.getByRole('row', { name: new RegExp(`${name} \\(editado\\)`) })).toBeVisible();
  await page.getByRole('button', { name: `Excluir ${name} (editado)` }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Excluir' }).click();
  await expect(page.getByText('Excluído. Está na lixeira.')).toBeVisible();

  const account = `Banco E2E ${Date.now()}`;
  await page.goto('/registry/financial-accounts');
  await page.getByRole('button', { name: 'Nova conta' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Nome').fill(account);
  await dialog.getByLabel('Código do banco').fill('341');
  await dialog.getByLabel('Banco', { exact: true }).fill('Itaú');
  await dialog.getByLabel('Saldo inicial (R$)').fill('250,00');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/account-form.png` });
  await dialog.getByRole('button', { name: 'Salvar' }).click();
  await expect(page.getByText('Conta criada.')).toBeVisible();
  const row = page.getByRole('row', { name: new RegExp(account) });
  await expect(row).toContainText('R$ 250,00');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/accounts-register.png`, fullPage: true });
  await page.getByRole('button', { name: `Excluir ${account}` }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Excluir' }).click();
  await expect(page.getByText('Excluído. Está na lixeira.')).toBeVisible();
  await expect(row).toHaveCount(0);
});

test('the seller sees only the reports they can emit', async ({ page }) => {
  const seller = process.env.E2E_SELLER_EMAIL;
  test.skip(!seller, 'E2E_SELLER_EMAIL not set');
  await signIn(page, seller, '/reports');
  await expect(page.getByRole('link', { name: /Lista de preços/ })).toBeVisible();
  await expect(page.getByRole('link', { name: /DRE/ })).toHaveCount(0);
});
