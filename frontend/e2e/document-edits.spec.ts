import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { randomDocument } from './helpers';

test('edits return to the saved document after a single empty 204 response', async ({ page, request }) => {
  const email = `edits-${randomUUID()}@example.test`;
  const password = randomUUID() + 'Aa1!';
  const signup = await request.post('/api/v1/auth/signup', {
    data: {
      user: { name: 'Teste', email, password, acceptTerms: true },
      company: { cnpj: randomDocument(14), legalName: 'Teste LTDA', tradeName: 'Teste' },
    },
  });
  expect(signup.status()).toBe(201);
  const headers = { Authorization: 'Bearer ' + (await signup.json()).accessToken };
  async function firstId(path: string): Promise<string> {
    const result = await request.get('/api/v1/' + path, { headers });
    expect(result.status(), path).toBe(200);
    return (await result.json())[0].id;
  }
  async function create(path: string, data: object): Promise<string> {
    const result = await request.post('/api/v1/' + path, { headers, data });
    expect(result.status(), path).toBe(201);
    return (await result.json()).id;
  }

  const storeId = await firstId('stores');
  const warehouseId = await firstId('warehouses');
  const supplierId = await create('partners', { name: 'Fornecedor', personType: 'company', document: randomDocument(14), isSupplier: true });
  const productId = await create('products', { sku: 'P1', name: 'Produto', unitId: await firstId('units?code=UN'), salePrice: '20', costPrice: '5' });
  const items = [{ productId, quantity: '2', unitCost: '5' }];
  const toWarehouseId = await create('warehouses', { storeId, name: 'Vitrine', code: 'D02' });
  const documents = [
    ['purchase-orders', 'purchasing/orders', '#notes', { supplierId, storeId, warehouseId, items }],
    ['purchase-receipts', 'purchasing/receipts', '#notes', { supplierId, warehouseId, items, generatePayable: false }],
    ['stock/transfers', 'inventory/transfers', '#transfer-notes', { fromWarehouseId: warehouseId, toWarehouseId, items: [{ productId, quantity: '2' }] }],
    ['financial-titles', 'finance/titles', '#title-notes', {
      kind: 'receivable', description: 'Serviço', categoryId: await firstId('financial-categories?code=1.02'),
      totalAmount: '100', installments: [{ dueDate: '2027-01-01', amount: '100' }],
    }],
  ] as const;

  await page.goto('/auth/signin');
  await page.getByLabel('E-mail').fill(email);
  await page.getByLabel('Senha', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar', exact: true }).click();
  await expect(page).not.toHaveURL(/\/auth\//);

  // Vite proxies /api/v1, while direct clients call /v1.
  const apiPath = (url: string) => new URL(url).pathname.replace(/^\/api(?=\/v1\/)/, '');
  const writes: string[] = [];
  page.on('request', (req) => {
    if (req.method() === 'PUT') writes.push(apiPath(req.url()));
  });
  for (const [resource, route, field, body] of documents) {
    await test.step(resource, async () => {
      const id = await create(resource, body);
      const detail = `/${route}/${id}`;
      const path = `/v1/${resource}/${id}`;
      await page.goto(detail + '/edit');
      const notes = 'Alteração em ' + resource;
      await page.locator(field).fill(notes);
      const response = page.waitForResponse((res) => apiPath(res.url()) === path && res.request().method() === 'PUT');
      await page.getByRole('button', { name: 'Salvar', exact: true }).click();
      expect((await response).status()).toBe(204);
      await expect(page).toHaveURL(detail);
      expect(writes.filter((url) => url === path)).toHaveLength(1);
      const saved = await request.get('/api' + path, { headers });
      expect(await saved.json()).toMatchObject({ id, notes });
    });
  }
});
