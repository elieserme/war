import { expect, type Page, test } from '@playwright/test';
import { SHOTS, signIn } from './helpers';

/** The PDV of the first store, with its cash open. */
async function openPos(page: Page, email?: string) {
  await signIn(page, email, '/pos');
  await expect(page.getByRole('heading', { name: 'PDV' })).toBeVisible();
  // The demo company has two stores: the switcher is there once the stores load
  const store = page.getByRole('combobox', { name: 'Loja' });
  await expect(store).toBeVisible();
  if (/Escolha/.test((await store.textContent()) ?? '')) {
    await store.click();
    await page.getByRole('option', { name: 'MATRIZ' }).click();
  }
  // Asked once when the operator has no open cash
  const dialog = page.getByRole('dialog', { name: 'Abrir caixa' });
  await expect(dialog.or(page.getByText('Caixa aberto', { exact: true }))).toBeVisible({ timeout: 15_000 });
  if (await dialog.isVisible()) {
    await dialog.getByLabel('Troco inicial (R$)').fill('100,00');
    await dialog.getByRole('button', { name: 'Abrir caixa' }).click();
    await expect(page.getByText('Caixa aberto', { exact: true })).toBeVisible();
  }
}

test('PDV: barcode, grid, quantity, cash with change, receipt', async ({ page }) => {
  await openPos(page);

  // The scanner types the code and Enter
  const search = page.getByRole('combobox', { name: 'Buscar produto' });
  await search.fill('2000000001159');
  await search.press('Enter');
  const cart = page.getByRole('complementary', { name: 'Carrinho' });
  await expect(cart.getByRole('listitem')).toHaveCount(1);

  // A card of the grid, then one more of the first line
  await page.getByRole('button', { name: /^Adicionar / }).nth(1).click();
  await expect(cart.getByRole('listitem')).toHaveCount(2);
  await cart.getByRole('button', { name: 'Mais um' }).first().click();
  await expect(cart.getByLabel('Quantidade').first()).toHaveValue('2');
  await expect(page.getByTestId('pos-total')).not.toHaveText('R$ 0,00');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/pos.png` });

  // F9: the payment, in cash with change
  await page.keyboard.press('F9');
  const payment = page.getByRole('dialog', { name: 'Pagamento' });
  await payment.getByRole('button', { name: 'Dinheiro' }).click();
  await payment.getByLabel('Valor recebido').fill('1000');
  await expect(payment.getByTestId('remaining')).toHaveText('R$ 0,00');
  await expect(payment.getByTestId('change')).not.toHaveText('R$ 0,00');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/pos-payment.png` });
  await payment.getByRole('button', { name: 'Concluir venda' }).click();

  await expect(page.getByRole('heading', { name: 'Venda concluída' })).toBeVisible();
  const code = (await page.getByText(/^PV-\d+$/).textContent())!;
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/pos-done.png` });
  await page.getByRole('button', { name: /Nova venda/ }).click();
  await expect(page.getByText('Busque um produto ou leia o código de barras.')).toBeVisible();

  // The sale in the list, and its receipt
  await page.goto(`/sales/orders?q=${code}`);
  await page.getByRole('row', { name: new RegExp(code) }).click();
  await expect(page.locator('h1', { hasText: `Venda ${code}` })).toBeVisible();
  await expect(page.getByText('Concluída').first()).toBeVisible();
  await expect(page.getByText('Troco')).toBeVisible();
  const id = page.url().split('/').pop();
  await page.goto(`/print/sales/${id}?format=receipt&auto=0`);
  await expect(page.getByText(`COMPROVANTE DE VENDA ${code}`)).toBeVisible();
  await expect(page.getByText('TOTAL', { exact: true })).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/receipt.png`, fullPage: true });
  await page.goto(`/print/sales/${id}?format=a4&auto=0`);
  await expect(page.getByText('Pedido de venda', { exact: true })).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/a4.png`, fullPage: true });
});

test('order: quote with customer, confirm, complete with PIX, cancel', async ({ page }) => {
  await signIn(page, undefined, '/sales/new?type=quote');
  await expect(page.locator('h1', { hasText: 'Novo orçamento' })).toBeVisible();
  const store = page.getByRole('combobox', { name: 'Loja' });
  // The demo company has two stores: the select is there once they load
  await expect(store).toBeVisible();
  await store.click();
  await page.getByRole('option', { name: 'MATRIZ' }).click();
  await page.getByRole('combobox', { name: 'Cliente' }).click();
  await page.getByPlaceholder('Nome, CPF ou CNPJ').fill('a');
  await page.getByRole('option').first().click();

  const search = page.getByRole('combobox', { name: 'Buscar produto' });
  await search.fill('cabo');
  await page.getByRole('option').first().click();
  await search.fill('fone');
  await page.getByRole('option').first().click();
  await expect(page.getByRole('row')).toHaveCount(3);
  await page.getByLabel('Quantidade').first().fill('3');
  await page.getByLabel('Desconto geral').fill('5');
  await page.getByLabel('Frete (R$)').fill('12,50');
  await expect(page.getByTestId('sale-total')).not.toHaveText('R$ 0,00');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/sale-form.png`, fullPage: true });
  await page.getByRole('button', { name: 'Salvar orçamento' }).click();

  await expect(page.locator('h1', { hasText: /Orçamento PV-/ })).toBeVisible();
  await page.getByRole('button', { name: 'Confirmar' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Confirmar' }).click();
  await expect(page.getByText('Venda confirmada.')).toBeVisible();
  await expect(page.locator('h1', { hasText: /Venda PV-/ })).toContainText('Confirmada');

  await page.getByRole('button', { name: 'Concluir' }).click();
  const payment = page.getByRole('dialog', { name: 'Pagamento' });
  await payment.getByRole('button', { name: 'PIX' }).click();
  await payment.getByRole('button', { name: 'Concluir venda' }).click();
  await expect(page.getByText('Venda concluída.')).toBeVisible();
  await expect(page.locator('h1')).toContainText('Concluída');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/sale-page.png`, fullPage: true });

  await page.getByRole('button', { name: 'Cancelar' }).click();
  await page.getByLabel('Motivo').fill('Cliente desistiu (teste E2E)');
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancelar venda' }).click();
  await expect(page.locator('h1')).toContainText('Cancelada');
  await expect(page.getByText(/Cliente desistiu/)).toBeVisible();
});

test('lists: orders and quotes by status', async ({ page }) => {
  await signIn(page, undefined, '/sales/orders');
  await expect(page.locator('h1', { hasText: 'Pedidos' })).toBeVisible();
  await expect(page.getByText(/de \d+/).first()).toBeVisible();
  await page.getByRole('combobox', { name: 'Situação' }).click();
  await page.getByRole('option', { name: 'Concluída' }).click();
  await expect(page).toHaveURL(/status=completed/);
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/sales.png`, fullPage: true });
  await page.goto('/sales/quotes');
  await expect(page.locator('h1', { hasText: 'Orçamentos' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Novo orçamento' })).toBeVisible();
});

test('a seller cannot give a discount above the limit', async ({ page }) => {
  test.skip(!process.env.E2E_SELLER_EMAIL, 'E2E_SELLER_EMAIL not set');
  await signIn(page, process.env.E2E_SELLER_EMAIL, '/pos');
  await expect(page.getByRole('heading', { name: 'PDV' })).toBeVisible();
  const cash = page.getByRole('dialog', { name: 'Abrir caixa' });
  await page.waitForTimeout(1500);
  if (await cash.isVisible()) await cash.getByRole('button', { name: 'Agora não' }).click();
  await page.getByRole('button', { name: /^Adicionar / }).first().click();
  const total = await page.getByTestId('pos-total').textContent();
  const value = Number(total!.replace(/[^\d,]/g, '').replace(',', '.'));
  await page.getByLabel('Desconto (R$)').fill(String(Math.ceil(value / 2)).replace('.', ','));
  await expect(page.getByText(/exige a aprovação de um gerente/)).toBeVisible();
  await expect(page.getByRole('button', { name: /Pagar/ })).toBeDisabled();
});
