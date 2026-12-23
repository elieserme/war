import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { randomDocument } from './helpers';

test('company selection survives a refresh and isolates the product list', async ({
  page,
  request,
}) => {
  const email = 'switch-' + randomUUID() + '@example.test';
  const password = randomUUID() + 'Aa1!';
  const company = (tradeName: string) => ({
    tradeName,
    cnpj: randomDocument(14),
    legalName: tradeName + ' LTDA',
  });
  const first = company('Origem');
  const second = company('Destino');
  const signup = await request.post('/api/v1/auth/signup', {
    data: {
      user: { name: 'Teste', email, password, acceptTerms: true },
      company: first,
    },
  });
  expect(signup.status()).toBe(201);
  const headers = {
    Authorization: 'Bearer ' + (await signup.json()).accessToken,
  };
  const plans = await request.get('/api/v1/billing/plans', { headers });
  const plan = (await plans.json()).find(
    (p: { maxStores: number | null }) =>
      p.maxStores == null || p.maxStores >= 2,
  );
  const upgrade = await request.put('/api/v1/billing/subscription/plan', {
    headers,
    data: { planId: plan.id },
  });
  expect(upgrade.status()).toBe(200);
  const created = await request.post('/api/v1/companies', {
    headers,
    data: second,
  });
  expect(created.status()).toBe(201);
  const units = await request.get('/api/v1/units?code=UN', { headers });
  const product = await request.post('/api/v1/products', {
    headers,
    data: {
      name: 'Produto exclusivo',
      sku: 'EXC',
      salePrice: '10',
      unitId: (await units.json())[0].id,
    },
  });
  expect(product.status()).toBe(201);

  await page.goto('/auth/signin');
  await page.getByLabel('E-mail').fill(email);
  await page.getByLabel('Senha', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar', exact: true }).click();
  await expect(page).not.toHaveURL(/\/auth\/signin/);
  for (const target of [second, first]) {
    await page.goto('/auth/select-company');
    const switched = page.waitForResponse(
      (r) =>
        r.url().endsWith('/auth/switch-tenant') &&
        r.request().method() === 'POST',
    );
    await page
      .getByRole('button', { name: new RegExp(target.tradeName) })
      .click();
    expect((await (await switched).json()).company.id).toBe(target.cnpj);
    await expect(page).toHaveURL(/\/$/);
    const list = page.waitForResponse(
      (r) =>
        new URL(r.url()).pathname.endsWith('/v1/products') &&
        r.request().method() === 'GET',
    );
    await page.goto('/registry/products');
    const products = await list;
    expect(products.status()).toBe(200);
    expect((await products.json()).map((p: { sku: string }) => p.sku)).toEqual(
      target === first ? ['EXC'] : [],
    );
  }
});
