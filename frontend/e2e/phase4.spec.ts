import { expect, type Page, test } from '@playwright/test';
import { SHOTS, signIn } from './helpers';

/** Opens a service order through the form; returns its code. */
async function newOrder(page: Page, issue: string, withItems = true) {
  await page.goto('/service-orders/new');
  await expect(page.locator('h1', { hasText: 'Nova OS' })).toBeVisible();
  const store = page.getByRole('combobox', { name: 'Loja' });
  // The demo company has two stores: the select is there once they load
  await expect(store).toBeVisible();
  await store.click();
  await page.getByRole('option', { name: 'MATRIZ' }).click();
  await page.getByRole('combobox', { name: 'Cliente' }).click();
  await page.getByPlaceholder('Nome, CPF ou CNPJ').fill('a');
  await page.getByRole('option').first().click();
  await expect(page.getByLabel('Contato', { exact: true })).not.toHaveValue('');
  await page.getByLabel('Tipo (celular, notebook…)').fill('Celular');
  await page.getByLabel('Marca').fill('Samsung');
  await page.getByLabel('Modelo').fill('A54');
  await page.getByLabel('Acessórios deixados').fill('Capinha');
  await page.getByLabel('Problema relatado').fill(issue);
  if (withItems) {
    const search = page.getByRole('combobox', { name: 'Buscar produto' });
    await search.fill('tela');
    await page.getByRole('option').first().click();
    await search.fill('diagn');
    await page.getByRole('option').first().click();
    await expect(page.getByRole('row')).toHaveCount(3);
  }
  await page.getByLabel('Prometida para').fill('2026-12-20T15:00');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/os-form.png`, fullPage: true });
  await page.getByRole('button', { name: 'Abrir OS' }).click();
  await expect(page.locator('h1', { hasText: /OS-\d+/ })).toBeVisible();
  return (await page.locator('h1').textContent())!.match(/OS-\d+/)![0];
}

test('service order: open, diagnose, quote, approve, execute, complete, deliver with signature', async ({ page }) => {
  await signIn(page, undefined, '/service-orders');
  test.setTimeout(120_000);
  const code = await newOrder(page, 'Tela quebrada após queda (E2E)');
  await expect(page.getByText('Aberta').first()).toBeVisible();

  await page.getByRole('button', { name: 'Iniciar diagnóstico' }).click();
  await expect(page.locator('h1')).toContainText('Em diagnóstico');
  await page.getByRole('button', { name: 'Enviar orçamento' }).click();
  await expect(page.locator('h1')).toContainText('Aguardando aprovação');

  await page.getByRole('button', { name: 'Registrar resposta' }).click();
  const approval = page.getByRole('dialog');
  await approval.getByRole('button', { name: 'Registrar' }).click();
  await expect(page.locator('h1')).toContainText('Aprovada');

  await page.getByRole('button', { name: 'Iniciar execução' }).click();
  await expect(page.locator('h1')).toContainText('Em execução');
  await page.getByRole('button', { name: 'Concluir' }).click();
  const complete = page.getByRole('dialog');
  await complete.getByLabel('Solução').fill('Troca da tela (E2E)');
  await complete.getByRole('button', { name: 'Concluir' }).click();
  await expect(page.locator('h1')).toContainText('Concluída');

  await page.getByRole('button', { name: 'Entregar' }).click();
  const deliver = page.getByRole('dialog');
  const pad = deliver.getByLabel('Assinatura do cliente');
  const box = (await pad.boundingBox())!;
  await page.mouse.move(box.x + 30, box.y + 60);
  await page.mouse.down();
  for (let i = 1; i <= 10; i++) await page.mouse.move(box.x + 30 + i * 25, box.y + 60 + (i % 2 ? 25 : -15));
  await page.mouse.up();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/os-deliver.png` });
  await deliver.getByRole('button', { name: 'Receber e entregar' }).click();
  const payment = page.getByRole('dialog', { name: 'Pagamento' });
  await payment.getByRole('button', { name: 'PIX' }).click();
  await payment.getByRole('button', { name: 'Concluir venda' }).click();
  await expect(page.locator('h1')).toContainText('Entregue');

  await page.getByRole('tab', { name: 'Andamento' }).click();
  await expect(page.getByText(/Aprovada por/)).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/os-page.png`, fullPage: true });

  const id = page.url().split('/').pop();
  await page.goto(`/print/service-orders/${id}?auto=0`);
  const heading = page.getByText('Ordem de serviço', { exact: true });
  await expect(heading).toBeVisible();
  await expect(heading.locator('..').getByText(code, { exact: true })).toBeVisible();
  await expect(page.getByText('Troca da tela (E2E)')).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/os-print.png`, fullPage: true });
});

test('board: drag to the next status, an invalid move goes back', async ({ page }) => {
  await signIn(page, undefined, '/service-orders');
  test.setTimeout(120_000);
  const code = await newOrder(page, 'Não liga (E2E quadro)', false);
  await page.goto('/service-orders/board');
  const card = page.locator('[data-slot="board-card"]', { hasText: code });
  await expect(card).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/board.png` });

  const drag = async (to: string) => {
    await card.hover();
    const from = (await card.boundingBox())!;
    const destination = page.locator('[data-slot="board-column"]').filter({
      has: page.getByRole('heading', { name: to, exact: true }),
    });
    const column = (await destination.boundingBox())!;
    await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(from.x + from.width / 2 + 20, from.y + from.height / 2 + 5);
    // Dropped at the height of the card, inside the column of destination
    await page.mouse.move(column.x + column.width / 2, from.y + from.height / 2, { steps: 3 });
    await expect(destination).toHaveClass(/ring-2/);
    await page.mouse.up();
  };

  const refreshed = page.waitForResponse((r) => r.url().endsWith('/service-orders/board') && r.ok());
  await drag('Em diagnóstico');
  await expect(page.getByText('OS em "Em diagnóstico".')).toBeVisible();

  await refreshed;
  await expect(page.locator('[data-status="diagnosing"]')).toContainText(code);
  // Em diagnóstico → Aberta is not a move
  await drag('Aberta');
  await expect(page.getByText(/A OS não vai de "Em diagnóstico" para "Aberta"/)).toBeVisible();
  await expect(page.locator('[data-slot="board-column"][data-status="diagnosing"]')).toContainText(code);
  await card.getByRole('button', { name: code, exact: true }).click();
  await expect(page.locator('h1')).toContainText('Em diagnóstico');

  // Out of the board, so the next runs find it as it was
  await page.getByRole('button', { name: 'Cancelar', exact: true }).click();
  await page.getByLabel('Motivo').fill('Fim do teste E2E');
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancelar OS' }).click();
  await expect(page.locator('h1')).toContainText('Cancelada');
});

test('list: filters by status', async ({ page }) => {
  await signIn(page, undefined, '/service-orders');
  await expect(page.locator('h1', { hasText: 'Lista' })).toBeVisible();
  await page.getByRole('combobox', { name: 'Situação' }).click();
  await page.getByRole('option', { name: 'Em execução' }).click();
  await expect(page).toHaveURL(/status=in_progress/);
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/os-list.png`, fullPage: true });
});
