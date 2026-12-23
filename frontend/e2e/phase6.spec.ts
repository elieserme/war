import { expect, type Page, test } from '@playwright/test';
import { SHOTS, signIn } from './helpers';

async function pick(page: Page, label: string, option: string | RegExp) {
  await page.getByRole('combobox', { name: label, exact: true }).click();
  await page.getByRole('option', { name: option }).first().click();
}

test('payable: a title in two installments, the first paid with interest, the payment reversed', async ({ page }) => {
  const description = `Aluguel E2E ${Date.now()}`;
  await signIn(page, undefined, '/finance/payables');
  await page.getByRole('link', { name: 'Nova conta a pagar' }).click();
  await page.getByLabel('Descrição').fill(description);
  await pick(page, 'Categoria', /Aluguel/);
  await page.getByLabel('Valor total (R$)').fill('1000');
  await page.getByLabel('Parcelas digitadas').click();
  await page.getByRole('button', { name: 'Parcela', exact: true }).click();
  await page.getByLabel('Valor 1').fill('600');
  await page.getByRole('button', { name: 'Parcela', exact: true }).click();
  await expect(page.getByLabel('Valor 2')).toHaveValue('400,00');
  const firstDue = await page.getByLabel('Vencimento 1').inputValue();
  const nextDue = new Date(firstDue + 'T00:00:00Z');
  nextDue.setUTCDate(nextDue.getUTCDate() + 1);
  await page.getByLabel('Vencimento 2').fill(nextDue.toISOString().slice(0, 10));
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/title-form.png`, fullPage: true });
  await page.getByRole('button', { name: 'Criar título' }).click();
  await expect(page.locator('h1')).toContainText('Em aberto');

  await page.getByRole('button', { name: 'Pagar' }).first().click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByLabel('Valor (R$)')).toHaveValue('600,00');
  await dialog.getByLabel('Juros (R$)').fill('6');
  await expect(dialog.getByTestId('settle-total')).toHaveText('R$ 606,00');
  await dialog.getByRole('button', { name: 'Pagar' }).click();
  await expect(page.getByText('Pagamento registrado.')).toBeVisible();
  await expect(page.locator('h1')).toContainText('Pago em parte');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/title.png`, fullPage: true });

  // The list of payables shows the second installment still open
  await page.goto('/finance/payables');
  await page.getByPlaceholder('Descrição, código ou documento').fill(description);
  await expect(page).toHaveURL(/q=/);
  // The rows of this title only (the list keeps the previous rows while the search loads)
  await expect(page.getByRole('row', { name: new RegExp(`${description}.*parcela 2/2`) })).toBeVisible();
  await expect(page.getByRole('row', { name: new RegExp(`${description}.*parcela 1/2`) })).toHaveCount(0);
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/payables.png`, fullPage: true });

  // The statement of the account: reverse the payment
  await page.goto('/finance/accounts');
  await page.getByRole('link', { name: /Conta bancária/ }).click();
  const row = page.getByRole('row', { name: new RegExp(description) }).first();
  await expect(row).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/statement.png`, fullPage: true });
  await row.getByRole('button', { name: 'Estornar' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Estornar' }).click();
  await expect(page.getByText('Lançamento estornado.')).toBeVisible();
});

test('cash: supply, withdrawal and close with the amount counted', async ({ page }) => {
  await signIn(page, undefined, '/finance/cash-sessions');
  // FILIAL CENTRO: the PDV test uses the cash of MATRIZ at the same time
  await page.getByRole('button', { name: 'Loja', exact: true }).click();
  await page.getByRole('menuitem', { name: 'FILIAL CENTRO' }).click();
  await expect(page.getByRole('button', { name: 'Loja', exact: true })).toContainText('FILIAL CENTRO');
  await expect(page.getByText(/Caixa aberto desde|O caixa da loja está fechado/)).toBeVisible();
  if (await page.getByRole('button', { name: 'Abrir caixa' }).isVisible()) {
    await page.getByRole('button', { name: 'Abrir caixa' }).click();
    const open = page.getByRole('dialog');
    await open.getByLabel('Troco inicial (R$)').fill('100');
    await open.getByRole('button', { name: 'Abrir caixa' }).click();
  }
  await expect(page.getByText(/Caixa aberto desde/)).toBeVisible();
  const expected = async () => Number((await page.getByTestId('cash-expected').textContent())!.replace(/[^\d,]/g, '').replace(',', '.'));
  await expect(page.getByTestId('cash-expected')).toBeVisible();
  const before = await expected();

  await page.getByRole('button', { name: 'Suprimento' }).click();
  await page.getByRole('dialog').getByLabel('Valor (R$)').fill('50');
  await page.getByRole('dialog').getByRole('button', { name: 'Registrar' }).click();
  await expect(page.getByText('Suprimento registrado.')).toBeVisible();
  await page.getByRole('button', { name: 'Sangria' }).click();
  await page.getByRole('dialog').getByLabel('Valor (R$)').fill('20');
  await page.getByRole('dialog').getByLabel('Motivo').fill('Cofre');
  await page.getByRole('dialog').getByRole('button', { name: 'Registrar' }).click();
  await expect(page.getByText('Sangria registrada.')).toBeVisible();
  await expect.poll(expected).toBeCloseTo(before + 30, 2);
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/cash.png`, fullPage: true });

  await page.getByRole('button', { name: 'Fechar caixa' }).click();
  const close = page.getByRole('dialog');
  await close.getByLabel('Contado (R$)').fill((before + 30 - 1).toFixed(2).replace('.', ','));
  await expect(close.getByTestId('close-difference')).toContainText('Falta');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/cash-close.png` });
  await close.getByRole('button', { name: 'Fechar caixa' }).click();
  await expect(page.getByText(/Caixa fechado com falta de R\$\s1,00/)).toBeVisible();
  await expect(page.getByText('O caixa da loja está fechado')).toBeVisible();
});

test('transfer between accounts', async ({ page }) => {
  await signIn(page, undefined, '/finance/transfers');
  await page.getByRole('button', { name: 'Nova transferência' }).click();
  const dialog = page.getByRole('dialog');
  await pick(page, 'De', /Caixa da loja/);
  await pick(page, 'Para', /Conta bancária/);
  await dialog.getByLabel('Valor (R$)').fill('10');
  await dialog.getByLabel('Descrição').fill('Depósito E2E');
  await dialog.getByRole('button', { name: 'Transferir' }).click();
  await expect(page.getByText('Transferência registrada.')).toBeVisible();
  await expect(page.getByRole('row', { name: /Depósito E2E/ }).first()).toBeVisible();
});
