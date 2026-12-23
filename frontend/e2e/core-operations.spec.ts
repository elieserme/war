import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { randomDocument } from './helpers';

test('blind review, transit, consumption and cash refund share the same stock', async ({
  page,
  request,
}) => {
  test.setTimeout(180_000);
  page.setDefaultTimeout(20_000);
  const email = 'operations-' + randomUUID() + '@example.test';
  const password = randomUUID() + 'Aa1!';
  const cnpj = randomDocument(14);
  const signup = await request.post('/api/v1/auth/signup', {
    data: {
      user: { name: 'Teste', email, password, acceptTerms: true },
      company: { cnpj, legalName: 'Teste LTDA', tradeName: 'Teste' },
    },
  });
  expect(signup.status()).toBe(201);
  const headers = {
    Authorization: 'Bearer ' + (await signup.json()).accessToken,
  };
  const get = async (path: string) => {
    const res = await request.get('/api/v1' + path, { headers });
    expect(res.status(), path).toBe(200);
    return res.json();
  };
  const create = async (path: string, data: object) => {
    const res = await request.post('/api/v1' + path, { headers, data });
    expect(res.status(), path).toBe(201);
    return (await res.json()).id as string;
  };
  const storeId = (await get('/stores'))[0].id;
  const warehouseId = (await get('/warehouses?isDefault=true'))[0].id;
  const productId = await create('/products', {
    sku: 'CAF',
    name: 'Café',
    salePrice: '10',
    unitId: (await get('/units?code=UN'))[0].id,
  });
  await create('/stock/adjustments', {
    warehouseId,
    reason: 'initial',
    items: [{ productId, quantity: '10', unitCost: '4' }],
  });
  const cash = (await get('/payment-methods?kind=cash'))[0];
  const session = await create('/cash-sessions/open', {
    storeId,
    financialAccountId: cash.financialAccountId,
    openingAmount: '0',
  });
  const count = await create('/inventory-counts/blind', {
    warehouseId,
    scope: 'full',
  });
  const button = (name: string) =>
    page.getByRole('button', { name, exact: true }).last();
  const action = async (name: string, suffix: string) => {
    const done = page.waitForResponse(
      (r) =>
        r.url().endsWith(suffix) &&
        ['POST', 'PUT'].includes(r.request().method()),
    );
    await button(name).click();
    expect((await done).ok(), suffix).toBe(true);
  };
  await page.goto('/auth/signin');
  await page.getByLabel('E-mail').fill(email);
  await page.getByLabel('Senha', { exact: true }).fill(password);
  await button('Entrar').click();
  await expect(page).not.toHaveURL(/\/auth\//);
  await page.goto('/inventory/counts/' + count);
  await action('Iniciar contagem', '/start');
  for (const value of ['9', '10']) {
    await page.locator('input[aria-label^="Contado de"]').fill(value);
    await action('Salvar contagens (1)', '/items');
    await page
      .getByLabel('Justificativa', { exact: true })
      .fill('Contagem física');
    await action('Enviar para aprovação', '/submit');
    if (value === '9') {
      await button('Solicitar recontagem').click();
      await action('Recontar', '/recount');
    }
  }
  await button('Aprovar e ajustar').click();
  await action('Aprovar e ajustar', '/approve');

  const plan = (await get('/billing/plans')).find(
    (p: { maxStores: number | null }) =>
      p.maxStores == null || p.maxStores >= 2,
  );
  const upgrade = await request.put('/api/v1/billing/subscription/plan', {
    headers,
    data: { planId: plan.id },
  });
  expect(upgrade.status()).toBe(200);
  const branch = await create('/stores', { name: 'Filial' });
  const toWarehouseId = (await get('/warehouses?storeId=' + branch))[0].id;
  const transfer = await create('/stock/transfers', {
    fromWarehouseId: warehouseId,
    toWarehouseId,
    items: [{ productId, quantity: '3' }],
  });
  await page.goto('/inventory/transfers/' + transfer);
  await action('Expedir transferência', '/dispatch');
  const settle = async (name: string, qty: string, suffix: string) => {
    await button(name).click();
    await page.getByLabel('Quantidade', { exact: true }).fill(qty);
    if (suffix === '/loss')
      await page.getByLabel(/Justificativa/).fill('Avaria em trânsito');
    await button('Revisar').click();
    await action('Confirmar', suffix);
  };
  await settle('Receber', '2', '/receive');
  await settle('Registrar extravio', '1', '/loss');
  const stamp = Date.now().toString(16).padStart(12, '0');
  const id =
    stamp.slice(0, 8) + '-' + stamp.slice(8) + '-7' + randomUUID().slice(15);
  await create('/stock/reservations', {
    id,
    warehouseId,
    items: [{ productId, quantity: '1' }],
  });
  await page.goto('/inventory/balances');
  await button('Reservas ativas').click();
  await settle('Consumir reserva', '1', '/consume');

  const sale = await create('/sales-orders', {
    storeId,
    complete: true,
    items: [{ productId, quantity: '2' }],
    payments: [{ paymentMethodId: cash.id, amount: '20' }],
  });
  await page.goto('/sales/orders/' + sale);
  await button('Devoluções').click();
  await page.getByRole('dialog').getByPlaceholder('0').fill('1');
  await page.getByLabel('Motivo da devolução').fill('Devolução parcial');
  const refund = page.waitForResponse(
    (r) => r.url().endsWith('/returns') && r.request().method() === 'POST',
  );
  await page.getByRole('button', { name: /^Devolver .* em dinheiro/ }).click();
  expect((await refund).status()).toBe(201);
  expect((await get('/cash-sessions/' + session + '/summary')).expected).toBe(
    '10.00',
  );
  expect((await get('/sales-orders/' + sale)).returnedAmount).toBe('10.00');
  const balances = await get('/stock/balances?productId=' + productId);
  const quantity = (id: string) =>
    balances.find((b: { warehouseId: string }) => b.warehouseId === id)
      .quantity;
  expect(quantity(warehouseId)).toBe('5.0000');
  expect(quantity(toWarehouseId)).toBe('2.0000');
  await page.goto('/settings/billing');
  await expect(
    page.getByRole('heading', { name: 'Faturas', exact: true }),
  ).toBeVisible();
  await expect(
    page.getByText('Plano ' + plan.name, { exact: true }),
  ).toBeVisible();
});
