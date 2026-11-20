import { expect, test } from '@playwright/test';
import { SHOTS, signIn } from './helpers';

/**
 * Suporte (04 §15): a user opens a ticket with a screenshot, sees it as a conversation and
 * answers it; the list shows it. E2E_SELLER_EMAIL is a seller of the same company (seed-demo).
 */

// A 2×2 PNG
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAFklEQVR4nGP4z8DAwMDAxMDAwMDAAAANHQEDK+mmyAAAAABJRU5ErkJggg==', 'base64');

test('a user opens a ticket with a file and answers it', async ({ page }) => {
  const seller = process.env.E2E_SELLER_EMAIL;
  test.skip(!seller, 'E2E_SELLER_EMAIL: a seller of the demo company');
  await signIn(page, seller, '/support');
  await expect(page.getByRole('heading', { name: 'Suporte' })).toBeVisible();
  await page.getByRole('button', { name: 'Novo chamado' }).click();
  const subject = `Erro ao imprimir ${Date.now()}`;
  await page.getByLabel('Assunto').fill(subject);
  await page.getByLabel('Categoria').click();
  await page.getByRole('option', { name: 'Problema' }).click();
  await page.getByLabel('Mensagem').fill('A impressão do orçamento sai em branco.\nSegue a tela.');
  await page.getByLabel('Anexar arquivos').setInputFiles({ name: 'tela.png', mimeType: 'image/png', buffer: PNG });
  await expect(page.getByText('tela.png')).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/support-new.png` });
  await page.getByRole('button', { name: 'Abrir chamado' }).click();

  // The ticket, as a conversation
  await expect(page).toHaveURL(/\/support\/[0-9a-f-]{36}$/);
  await expect(page.getByRole('heading', { name: new RegExp(subject) })).toBeVisible();
  await expect(page.getByText('Com o suporte')).toBeVisible();
  await expect(page.getByText('A impressão do orçamento sai em branco.')).toBeVisible();
  await expect(page.getByRole('img', { name: 'tela.png' })).toBeVisible();
  await page.getByPlaceholder('Escreva a sua resposta').fill('Acontece também no pedido.');
  await page.getByRole('button', { name: 'Enviar' }).click();
  await expect(page.getByText('Acontece também no pedido.')).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/support-ticket.png`, fullPage: true });

  // In the list
  await page.getByRole('link', { name: 'Chamados' }).click();
  await expect(page.getByText(subject)).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/support-list.png` });
});
