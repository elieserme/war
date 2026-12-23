import { expect, test } from '@playwright/test';
import { randomDocument, SHOTS, signIn } from './helpers';

/** A 1x1 PNG, for the upload of a product image. */
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64');

test('partner: create with address by CEP, profile, edit, delete and restore', async ({ page }) => {
  const id = Date.now();
  const name = `Cliente E2E ${id}`;
  await signIn(page, undefined, '/registry/partners');
  await page.getByRole('link', { name: 'Novo' }).click();
  await expect(page.locator('h1', { hasText: 'Novo cliente ou fornecedor' })).toBeVisible();

  await page.getByRole('combobox', { name: 'Tipo de pessoa' }).click();
  await page.getByRole('option', { name: 'Pessoa física' }).click();
  await page.getByLabel('CPF').fill(randomDocument(11));
  await page.getByLabel('Nome completo').fill(name);
  await page.getByLabel('E-mail').fill(`cliente.${id}@teste.decisao.net`);
  await page.getByLabel('Celular').fill('11987654321');
  await expect(page.getByLabel('Celular')).toHaveValue('(11) 98765-4321');

  await page.getByRole('button', { name: 'Endereço' }).click();
  await page.getByLabel('CEP').fill('01310100');
  await expect(page.getByLabel('Cidade')).toHaveValue(/São Paulo/, { timeout: 15_000 });
  await page.getByLabel('Número').fill('1000');
  await page.getByRole('button', { name: 'Contato', exact: true }).click();
  await page.getByLabel('Nome', { exact: true }).fill('Maria Contato');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/partner-form.png`, fullPage: true });
  await page.getByRole('button', { name: 'Salvar' }).click();

  // The profile
  await expect(page.locator('h1', { hasText: name })).toBeVisible();
  await expect(page.getByText('Comprou da empresa')).toBeVisible();
  await page.getByRole('tab', { name: /Endereços/ }).click();
  await expect(page.getByText(/Paulista/)).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/partner-profile.png`, fullPage: true });

  // Edit
  await page.getByRole('link', { name: 'Editar' }).click();
  await page.getByLabel('Apelido').fill(`Apelido ${id}`);
  await page.getByRole('button', { name: 'Salvar' }).click();
  await expect(page.locator('h1', { hasText: `Apelido ${id}` })).toBeVisible();
  await page.getByRole('tab', { name: 'Histórico' }).click();
  await expect(page.getByText(/Alterado/)).toBeVisible();
  await expect(page.getByText(/Apelido/).last()).toBeVisible();

  // Delete, then restore from the trash
  await page.getByRole('button', { name: 'Excluir' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Excluir' }).click();
  await expect(page).toHaveURL(/\/registry\/partners$/);
  await page.getByRole('link', { name: 'Lixeira' }).click();
  await expect(page.locator('h1', { hasText: 'Lixeira de clientes e fornecedores' })).toBeVisible();
  const row = page.getByRole('row', { name: new RegExp(`Apelido ${id}`) });
  await expect(row).toBeVisible();
  await row.getByRole('button', { name: 'Restaurar' }).click();
  await expect(page.getByText('Registro restaurado.')).toBeVisible();
  await page.goto(`/registry/partners?q=${encodeURIComponent(name)}`);
  await expect(page.getByRole('cell', { name: new RegExp(`Apelido ${id}`) })).toBeVisible();
});

test('partner: an invalid CNPJ and an empty name are refused before the API', async ({ page }) => {
  await signIn(page, undefined, '/registry/partners/new');
  await page.getByLabel('CNPJ').fill('11.222.333/0001-82');
  await page.getByRole('button', { name: 'Salvar' }).click();
  await expect(page.getByText('CNPJ inválido.')).toBeVisible();
  await expect(page.getByText('Informe o nome.')).toBeVisible();
});

test('product: create, upload an image, change the price, see it in the list', async ({ page }) => {
  const id = Date.now();
  const name = `Produto E2E ${id}`;
  await signIn(page, undefined, '/registry/products/new');
  await expect(page.locator('h1', { hasText: 'Novo produto ou serviço' })).toBeVisible();
  await page.getByLabel('Nome', { exact: true }).fill(name);
  await page.getByLabel('SKU').fill(`E2E-${id}`);
  await page.getByLabel('Custo').fill('10,00');
  await page.getByLabel('Markup (%)').fill('150');
  await page.getByRole('button', { name: 'Aplicar' }).click();
  await expect(page.getByLabel('Preço de venda')).toHaveValue('25,00');
  await page.getByLabel('NCM').fill('85444200');
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/product-form.png`, fullPage: true });
  await page.getByRole('button', { name: 'Salvar' }).click();

  // Created: the images tab
  await expect(page.locator('h1', { hasText: name })).toBeVisible();
  await expect(page.getByRole('tab', { name: 'Imagens' })).toHaveAttribute('data-state', 'active');
  await page.getByLabel('Imagem principal').setInputFiles({ name: 'foto.png', mimeType: 'image/png', buffer: PNG });
  await expect(page.getByText('Imagem principal atualizada.')).toBeVisible({ timeout: 20_000 });
  await expect(page.getByRole('button', { name: 'Trocar' })).toBeVisible();
  await page.getByLabel('Imagens da galeria').setInputFiles([
    { name: 'a.png', mimeType: 'image/png', buffer: PNG },
    { name: 'b.png', mimeType: 'image/png', buffer: PNG },
  ]);
  await expect(page.getByRole('button', { name: 'Excluir a imagem' })).toHaveCount(2, { timeout: 20_000 });
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/product-images.png`, fullPage: true });

  // A duplicated SKU is shown on the field (409 without a body)
  await page.goto('/registry/products/new');
  await page.getByLabel('Nome', { exact: true }).fill(`${name} 2`);
  await page.getByLabel('SKU').fill(`E2E-${id}`);
  await page.getByRole('button', { name: 'Salvar' }).click();
  await expect(page.getByText('Já existe um produto com este SKU ou código de barras.')).toBeVisible();

  // The list, with the image and the price
  await page.goto(`/registry/products?q=E2E-${id}`);
  const row = page.getByRole('row', { name: new RegExp(name) });
  await expect(row).toContainText('R$ 25,00');
  const thumbnail = row.getByAltText(name, { exact: true });
  await expect(thumbnail).toBeVisible();
  await expect.poll(() => thumbnail.evaluate((image: HTMLImageElement) => image.naturalWidth)).toBeGreaterThan(0);
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/products.png`, fullPage: true });
  await row.click();
  await page.getByLabel('Preço de venda').fill('29,90');
  await page.getByRole('button', { name: 'Salvar' }).click();
  await expect(page.getByText('Produto atualizado.')).toBeVisible();
});

test('categories: create a subcategory, edit it and delete it', async ({ page }) => {
  const id = Date.now();
  await signIn(page, undefined, '/registry/categories');
  await expect(page.getByRole('list', { name: 'Categorias' })).toBeVisible();
  await page.getByRole('button', { name: 'Ações de Celulares' }).click();
  await page.getByRole('menuitem', { name: 'Nova subcategoria' }).click();
  await page.getByLabel('Nome').fill(`Sub E2E ${id}`);
  await page.getByRole('button', { name: 'Salvar' }).click();
  await expect(page.getByRole('link', { name: `Sub E2E ${id}` })).toBeVisible();
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/categories.png`, fullPage: true });

  await page.getByRole('button', { name: `Ações de Sub E2E ${id}` }).click();
  await page.getByRole('menuitem', { name: 'Editar' }).click();
  await page.getByLabel('Nome').fill(`Sub E2E ${id} b`);
  await page.getByRole('button', { name: 'Salvar' }).click();
  await expect(page.getByRole('link', { name: `Sub E2E ${id} b` })).toBeVisible();

  // A category with products cannot be deleted; the new one can
  await page.getByRole('button', { name: 'Ações de Celulares' }).click();
  await page.getByRole('menuitem', { name: 'Excluir' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Excluir' }).click();
  await expect(page.getByRole('alertdialog')).toContainText(/subcategorias ou produtos|não pode/);
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancelar' }).click();

  await page.getByRole('button', { name: `Ações de Sub E2E ${id} b` }).click();
  await page.getByRole('menuitem', { name: 'Excluir' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Excluir' }).click();
  await expect(page.getByRole('link', { name: `Sub E2E ${id} b` })).toHaveCount(0);
});

test('a seller sees the registers without the buttons of the manager', async ({ page }) => {
  test.skip(!process.env.E2E_SELLER_EMAIL, 'E2E_SELLER_EMAIL not set');
  await signIn(page, process.env.E2E_SELLER_EMAIL, '/registry/products');
  await expect(page.locator('h1', { hasText: 'Produtos e serviços' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Novo' })).toHaveCount(0);
  await page.getByRole('row').nth(1).click();
  await expect(page.getByLabel('Custo')).toHaveCount(0);
  await expect(page.getByLabel('Nome', { exact: true })).toBeDisabled();
  await page.goto('/registry/products/new');
  await expect(page.getByText('Sem permissão')).toBeVisible();
});
