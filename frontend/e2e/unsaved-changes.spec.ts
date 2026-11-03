import { expect, test } from '@playwright/test';
import { signIn } from './helpers';

test('a form with changes not saved asks before it is left', async ({ page }) => {
  await signIn(page, undefined, '/registry/products/new');
  await expect(page.locator('h1', { hasText: 'Novo produto ou serviço' })).toBeVisible();
  const menu = page.getByRole('navigation', { name: 'Menu' });

  // Nothing typed: the menu goes
  await menu.getByRole('link', { name: 'Dashboard' }).click();
  await expect(page).toHaveURL(/\/$/);

  // Typed: the dialog; "Cancelar" stays with what was typed
  await page.goto('/registry/products/new');
  await page.getByLabel('Nome', { exact: true }).fill('Produto não salvo');
  await menu.getByRole('link', { name: 'Dashboard' }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Sair sem salvar?' });
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: 'Cancelar' }).click();
  await expect(page).toHaveURL(/\/registry\/products\/new$/);
  await expect(page.getByLabel('Nome', { exact: true })).toHaveValue('Produto não salvo');

  // "Sair sem salvar" goes
  await menu.getByRole('link', { name: 'Dashboard' }).click();
  await dialog.getByRole('button', { name: 'Sair sem salvar' }).click();
  await expect(page).toHaveURL(/\/$/);
});

test('the data of a product survive a look at the other tabs', async ({ page }) => {
  await signIn(page, undefined, '/registry/products');
  await page.getByRole('row').nth(1).click();
  await expect(page.getByRole('tab', { name: 'Dados' })).toBeVisible();
  await page.getByLabel('Preço de venda').fill('12,34');
  await page.getByRole('tab', { name: 'Imagens' }).click();
  await page.getByRole('tab', { name: 'Dados' }).click();
  await expect(page.getByLabel('Preço de venda')).toHaveValue('12,34');

  // Leaving with the change asks; the change is dropped
  await page.getByRole('navigation', { name: 'Menu' }).getByRole('link', { name: 'Dashboard' }).click();
  await page.getByRole('alertdialog', { name: 'Sair sem salvar?' }).getByRole('button', { name: 'Sair sem salvar' }).click();
  await expect(page).toHaveURL(/\/$/);
});
