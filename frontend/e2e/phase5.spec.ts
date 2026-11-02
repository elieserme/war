import { expect, type Page, test } from '@playwright/test';
import { SHOTS, signIn } from './helpers';

async function pick(page: Page, label: string, option: string | RegExp) {
  await page.getByRole('combobox', { name: label, exact: true }).click();
  await page.getByRole('option', { name: option }).first().click();
}

async function addProduct(page: Page, text: string) {
  const search = page.getByRole('combobox', { name: 'Buscar produto' }).first();
  await search.fill(text);
  await page.getByRole('option').first().click();
}

test('purchase: order, send, receive, confirm the receipt', async ({ page }) => {
  await signIn(page, undefined, '/purchasing/orders');
  await page.getByRole('link', { name: 'Novo pedido' }).click();
  await page.getByRole('combobox', { name: 'Fornecedor' }).click();
  await page.getByPlaceholder('Nome, CPF ou CNPJ').fill('a');
  await page.getByRole('option').first().click();
  if (await page.getByRole('combobox', { name: 'Loja', exact: true }).isVisible()) await pick(page, 'Loja', 'MATRIZ');
  await addProduct(page, 'cabo');
  const row = page.getByRole('row').nth(1);
  await row.getByLabel('Quantidade').fill('10');
  await row.getByLabel('Custo unitário').fill('12,50');
  await page.getByLabel('Frete (R$)').fill('5');
  await expect(page.getByTestId('purchase-total')).toHaveText('R$ 130,00');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/purchase-form.png`, fullPage: true });
  await page.getByRole('button', { name: 'Criar pedido' }).click();
  await expect(page.locator('h1')).toContainText('Rascunho');

  await page.getByRole('button', { name: 'Enviar ao fornecedor' }).click();
  await expect(page.locator('h1')).toContainText('Enviado');
  await page.getByRole('button', { name: 'Receber' }).click();
  await expect(page.locator('h1', { hasText: /REC-\d+/ })).toBeVisible();
  await expect(page.locator('h1')).toContainText('Rascunho');
  await page.getByRole('button', { name: 'Confirmar recebimento' }).click();
  await expect(page.locator('h1')).toContainText('Confirmado');
  await expect(page.getByRole('cell', { name: 'R$ 5,00' })).toBeVisible(); // the freight apportioned
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/receipt.png`, fullPage: true });

  await page.getByRole('link', { name: /PC-\d+/ }).click();
  await expect(page.locator('h1')).toContainText('Recebido');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/purchase-order.png`, fullPage: true });
});

test('stock: adjustment by the counted balance, then reversed', async ({ page }) => {
  await signIn(page, undefined, '/inventory/adjustments');
  await pick(page, 'Depósito', /D02/);
  await addProduct(page, 'cabo');
  await page.getByLabel('Saldo contado').first().fill('7');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/adjustment.png`, fullPage: true });
  await page.getByRole('button', { name: 'Lançar ajuste' }).click();
  await expect(page).toHaveURL(/\/inventory\/movements/);
  await expect(page.getByText(/Ajuste lançado|Nada a ajustar/)).toBeVisible();

  // Loss of 1: a movement that can be reversed
  await page.goto('/inventory/adjustments');
  await pick(page, 'Depósito', /D02/);
  await page.getByLabel(/Perda/).click();
  await addProduct(page, 'cabo');
  await page.getByLabel('Quantidade').first().fill('1');
  await page.getByRole('button', { name: 'Lançar ajuste' }).click();
  await expect(page.getByText('Ajuste lançado: 1 movimentação.')).toBeVisible();
  await page.getByRole('button', { name: 'Estornar' }).first().click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Estornar' }).click();
  await expect(page.getByText('Movimentação estornada.')).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/movements.png`, fullPage: true });
});

test('stock: transfer between warehouses and an inventory count', async ({ page }) => {
  await signIn(page, undefined, '/inventory/transfers');
  await page.getByRole('link', { name: 'Nova transferência' }).click();
  await addProduct(page, 'cabo');
  await pick(page, 'Origem', /D01/);
  await pick(page, 'Destino', /D02/);
  await page.getByRole('button', { name: 'Criar transferência' }).click();
  await expect(page.locator('h1')).toContainText('Rascunho');
  await page.getByRole('button', { name: 'Concluir transferência' }).click();
  await expect(page.locator('h1')).toContainText('Concluída');

  await page.goto('/inventory/counts/new');
  await pick(page, 'Depósito', /D02/);
  await page.getByLabel('Produtos escolhidos').click();
  await addProduct(page, 'cabo');
  await page.getByRole('button', { name: 'Abrir inventário' }).click();
  await expect(page.locator('h1')).toContainText('Aberto');
  await page.getByRole('button', { name: 'Iniciar contagem' }).click();
  await expect(page.locator('h1')).toContainText('Em contagem');
  await page.getByLabel(/^Contado de/).first().fill('3');
  await page.getByRole('button', { name: /Salvar contagens/ }).click();
  await expect(page.getByText('1 contagem salva.')).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/count.png`, fullPage: true });
  await page.getByRole('button', { name: 'Fechar inventário' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Fechar e ajustar' }).click();
  await expect(page.locator('h1')).toContainText('Fechado');
});

test('balances: below the minimum', async ({ page }) => {
  await signIn(page, undefined, '/inventory/balances');
  await page.getByLabel('Abaixo do mínimo').click();
  await expect(page).toHaveURL(/belowMin=true/);
  await expect(page.getByRole('switch', { name: 'Abaixo do mínimo' })).toBeChecked();
  await page.waitForLoadState('networkidle');
  // Every row is below the minimum: the available quantity in red
  await expect(page.locator('tbody tr').first().locator('.text-red-600')).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/balances.png`, fullPage: true });
});
