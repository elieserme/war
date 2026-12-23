import { randomUUID } from 'node:crypto';
import {
  expect,
  test,
  type APIRequestContext,
  type Page,
} from '@playwright/test';
import { randomDocument } from './helpers';

async function openSettings(page: Page, request: APIRequestContext) {
  const email = `issuer-${randomUUID()}@example.test`;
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
  await page.goto('/auth/signin');
  await page.getByLabel('E-mail').fill(email);
  await page.getByLabel('Senha', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Entrar', exact: true }).click();
  await expect(page).not.toHaveURL(/\/auth\//);
  await page.goto('/settings/fiscal');
  return { cnpj, headers };
}

test('store issuer survives reload and rejects an outdated edit', async ({
  page,
  request,
}) => {
  test.skip(
    process.env.VITE_FISCAL_NEXT !== 'true',
    'Requires the establishment settings page',
  );
  const { cnpj, headers } = await openSettings(page, request);
  const field = (name: string) => page.locator(`[name="${name}"]`);
  const save = page.getByRole('button', { name: 'Salvar emitente' });
  await field('cnpj').fill(cnpj);
  await field('state').selectOption('SP');
  await field('regime').selectOption('mei');
  await field('municipality').fill('3550308');
  page.once('dialog', (dialog) => dialog.accept());
  const write = page.waitForResponse(
    (r) =>
      r.request().method() === 'PUT' &&
      r.url().includes('/fiscal/establishments/'),
  );
  await save.click();
  const created = await write;
  expect(created.status()).toBe(200);
  await expect(page.getByText('Emitente · Revisão 1')).toBeVisible();
  await page.reload();
  await expect(field('cnpj')).toHaveValue(cnpj);
  await expect(field('cnpj')).toHaveAttribute('readonly', '');
  const file = field('file');
  await expect(file).toHaveAttribute('accept', '.pfx');
  await file.setInputFiles({
    name: 'invalid.p12',
    mimeType: 'application/octet-stream',
    buffer: Buffer.from('invalid'),
  });
  await field('password').fill(randomUUID());
  await page.getByRole('button', { name: 'Importar A1' }).click();
  await expect(page.getByText(/Escolha um arquivo A1/)).toBeVisible();
  await expect(file).toHaveValue('');
  await expect(field('password')).toHaveValue('');
  const edited = await request.put(created.url(), {
    headers,
    data: {
      cnpj,
      state: 'SP',
      municipality: '3550308',
      regime: 'simples_nacional',
      stateRegistration: '123',
      revision: 1,
    },
  });
  expect(edited.status()).toBe(200);
  await field('municipalRegistration').fill('456');
  await save.click();
  await expect(page.getByText(/Conflito de cadastro/)).toBeVisible();
  await page.getByRole('button', { name: 'Recarregar dados' }).click();
  await expect(page.getByText('Emitente · Revisão 2')).toBeVisible();
  await expect(field('regime')).toHaveValue('simples_nacional');
  await expect(field('municipalRegistration')).toHaveValue('');

  const terminal = '019b0151-055b-753b-9566-caa163deee39';
  const registered = await request.put('/api/v1/sync/devices/' + terminal, {
    headers,
    data: { platform: 'windows', pending: 0 },
  });
  expect(registered.status()).toBe(201);
  await page.reload();
  const create = page.getByRole('button', { name: 'Criar série' });
  await field('series').fill('1');
  await create.click();
  await expect(page.getByText(/Central · ID da série/)).toBeVisible();
  await field('series').fill('889');
  await field('terminalId').selectOption(terminal);
  page.once('dialog', (dialog) => dialog.accept());
  await create.click();
  await expect(page.getByText('Terminal ' + terminal)).toBeVisible();
  await page.reload();
  await expect(page.getByText('Terminal ' + terminal)).toBeVisible();
  await expect(
    page.getByText('NFC-e · Série 1', { exact: true }),
  ).toBeVisible();
  await field('series').fill('889');
  await create.click();
  await expect(page.getByText(/Esta série já existe/)).toBeVisible();

  const units = await request.get('/api/v1/units?code=UN', { headers });
  expect(units.status()).toBe(200);
  const product = await request.post('/api/v1/products', {
    headers,
    data: {
      sku: 'CAF',
      name: 'Café',
      unitId: (await units.json())[0].id,
      salePrice: '10.00',
      ncm: '19059090',
      origin: 0,
    },
  });
  expect(product.status()).toBe(201);
  const productId = product.headers().location.split('/').pop()!;
  const rules = created.url() + '/tax/rules';
  const published = await request.post(rules + '?expectedVersion=0', {
    headers,
    data: {
      scenario: {
        regime: 'simples_nacional',
        state: 'SP',
        destination: 'SP',
        operation: 'sale',
        recipient: 'consumer',
        classification: '19059090',
        origin: 0,
        cest: null,
        municipality: null,
      },
      validFrom: '2026-01-01',
      validUntil: null,
      reference: 'Teste local',
      cfop: '5102',
      components: [
        ['icms', '102'],
        ['pis', '07'],
        ['cofins', '07'],
      ].map(([tax, code]) => ({
        tax,
        code,
        rate: 0,
        reduction: 0,
        includeFreight: false,
        taxClass: null,
      })),
    },
  });
  expect(published.status()).toBe(201);
  const history = await request.get(rules, { headers });
  expect((await history.json())[0].id).toBe((await published.json()).id);
  const batch = await request.post(
    created.url() + '/homologation/nfce/catalog',
    { headers, data: [productId] },
  );
  expect(batch.status()).toBe(200);
  const catalog = await batch.json();
  expect(catalog.revision).toBe(2);
  expect(catalog.items[productId]).toMatchObject({
    sku: 'CAF',
    csosn: '102',
    cfop: '5102',
  });

  const documents = page.waitForResponse((r) =>
    r.url().endsWith('/simulation/documents'),
  );
  await page.goto('/fiscal/documents');
  expect((await documents).status()).toBe(200);
  await expect(
    page.getByText('Nenhum documento local registrado nesta loja.'),
  ).toBeVisible();
  await expect(page.getByRole('button', { name: 'Baixar XML' })).toHaveCount(0);
  const pending = page.waitForResponse((r) => r.url().endsWith('/nfce/issues'));
  await page.getByRole('button', { name: 'Pendências NFC-e SP' }).click();
  expect((await pending).status()).toBe(200);
  await expect(
    page.getByText('Nenhuma pendência de NFC-e nesta página.'),
  ).toBeVisible();

  const cursor = randomUUID();
  await page.route('**/nfce/issues*', async (route) => {
    const after = new URL(route.request().url()).searchParams.get('after');
    if (after !== null && after !== cursor) return route.abort();
    await route.fulfill({
      json: {
        items: [
          {
            documentId: after ? randomUUID() : cursor,
            saleId: randomUUID(),
            accessKey: (after ? '2' : '1').repeat(44),
            status: after ? 'authorized' : 'lookup',
            code: after ? '100' : '217',
            attempts: 2,
            cancelStatus: after ? 'review' : null,
            cancelCode: after ? '999' : null,
            cancelAttempts: after ? 3 : 0,
            canRecheck: false,
          },
        ],
        next: after ? null : cursor,
      },
    });
  });
  await page.getByRole('button', { name: 'Atualizar', exact: true }).click();
  await expect(page.getByText(/Em consulta 217/)).toBeVisible();
  await page.getByRole('button', { name: 'Próxima página' }).click();
  await expect(
    page.getByText(
      /Cancelamento Em revisão 999 · Tentativas de cancelamento: 3/,
    ),
  ).toBeVisible();
  await expect(
    page.getByRole('button', { name: 'Próxima página' }),
  ).toHaveCount(0);
  await page.unroute('**/nfce/issues*');
  await page.getByRole('button', { name: 'Numeração NFC-e' }).click();
  const picker = page.getByRole('combobox', { name: 'Série', exact: true });
  await expect(
    page.getByText('Nenhum número registrado neste intervalo.'),
  ).toBeVisible();
  // A window can be fully reconciled and still have another page to inspect.
  await page.route('**/series/*/gaps*', async (route) => {
    const after = new URL(route.request().url()).searchParams.get('after');
    if (after !== null && after !== '1000') return route.abort();
    return route.fulfill({
      json: {
        lastNumber: 1002,
        items: after
          ? [
              {
                number: 1001,
                status: 'awaiting_terminal',
                documentId: null,
                year: null,
              },
            ]
          : [],
        next: after ? null : 1000,
      },
    });
  });
  await picker.selectOption({ label: '889 · Terminal' });
  await expect(page.getByText('Nenhuma lacuna neste intervalo.')).toBeVisible();
  await page.getByRole('button', { name: 'Próxima página' }).click();
  await expect(page.getByText('Nº 1001 · Aguardando terminal')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Inutilizar' })).toHaveCount(0);
  await expect(
    page.getByRole('button', { name: 'Próxima página' }),
  ).toHaveCount(0);
  await page.unroute('**/series/*/gaps*');
  const restart = page.waitForRequest((req) => req.url().endsWith('/gaps'));
  await picker.selectOption({ label: '1 · Central' });
  await page.getByRole('button', { name: 'Atualizar', exact: true }).click();
  await restart;
  await expect(
    page.getByText('Nenhum número registrado neste intervalo.'),
  ).toBeVisible();
});

test('company settings save the grouped form in homologation', async ({
  page,
  request,
}) => {
  test.skip(
    process.env.VITE_FISCAL_NEXT !== 'false',
    'Requires the classic page with a simulated fiscal worker',
  );
  await openSettings(page, request);
  await page.getByText('Emitir NF-e', { exact: true }).click();
  const nature = page.getByLabel('Natureza da operação');
  await nature.fill('Venda local');
  const write = page.waitForResponse(
    (r) =>
      r.request().method() === 'PUT' && r.url().endsWith('/fiscal/settings'),
  );
  await page.getByRole('button', { name: 'Salvar', exact: true }).click();
  const saved = await write;
  expect(saved.status()).toBe(200);
  expect((await saved.json()).nfe.environment).toBe('homologacao');
  await page.reload();
  await expect(nature).toHaveValue('Venda local');
});
