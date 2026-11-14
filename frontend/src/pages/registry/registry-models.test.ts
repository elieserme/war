import { describe, expect, it } from 'vitest';
import { flattenTree, type CategoryNode } from '@/api/registers';
import { isValidCpf } from '@/shared/documents';
import { maskCpf } from '@/shared/masks';
import { subtreeIds } from './categories/categories-page';
import { emptyAddress, partnerSchema, partnerToValues, valuesToBody as partnerBody, type Partner } from './partners/partner-model';
import { currentPrice, productSchema, productToValues, valuesToBody as productBody, type Product } from './products/product-model';

const partner: Partner = {
  id: 'p1',
  code: null,
  personType: 'company',
  document: '11222333000181',
  name: 'Loja X Ltda',
  tradeName: 'Loja X',
  stateRegistration: null,
  ieIndicator: 'contributor',
  municipalRegistration: null,
  birthDate: null,
  email: 'contato@lojax.com.br',
  phone: '1133334444',
  mobile: null,
  whatsapp: null,
  isCustomer: true,
  isSupplier: false,
  creditLimit: '1500.00',
  defaultPaymentTermId: null,
  notes: null,
  tags: ['vip'],
  active: true,
  addresses: [
    { id: 'a1', kind: 'main', zipCode: '01310100', street: 'Av. Paulista', number: '1000', complement: null, district: 'Bela Vista', city: 'São Paulo', cityIbgeCode: '3550308', state: 'SP', country: 'BR', isDefault: true },
  ],
  contacts: [],
};

describe('partner model', () => {
  it('round-trips a partner through the form', () => {
    const values = partnerToValues(partner);
    expect(values.document).toBe('11.222.333/0001-81');
    expect(values.phone).toBe('(11) 3333-4444');
    expect(values.creditLimit).toBe('1500,00');
    expect(partnerSchema.safeParse(values).success).toBe(true);
    const { id: _id, ...expected } = partner;
    expect(partnerBody(values)).toEqual({ ...expected, creditLimit: '1500.00' });
  });

  it('validates the document by the type of person', () => {
    const values = partnerToValues(partner);
    expect(partnerSchema.safeParse({ ...values, document: '11.222.333/0001-82' }).success).toBe(false);
    expect(partnerSchema.safeParse({ ...values, personType: 'individual', document: '529.982.247-25' }).success).toBe(true);
    expect(partnerSchema.safeParse({ ...values, personType: 'individual', document: '529.982.247-26' }).success).toBe(false);
    expect(partnerSchema.safeParse({ ...values, document: '' }).success).toBe(true);
  });

  it('requires customer or supplier', () => {
    const result = partnerSchema.safeParse({ ...partnerToValues(partner), isCustomer: false, isSupplier: false });
    expect(result.success).toBe(false);
    expect(result.error?.issues[0].path).toEqual(['isCustomer']);
  });

  it('sends one default address, empty fields as null and unique tags', () => {
    const values = {
      ...partnerToValues(null),
      name: 'Ana',
      personType: 'individual' as const,
      birthDate: '1990-05-01',
      tags: 'vip, vip,  atacado ,',
      addresses: [{ ...emptyAddress(), street: 'Rua A', city: 'X', state: 'SP' }, { ...emptyAddress(), street: 'Rua B', city: 'Y', state: 'RJ', isDefault: true }],
    };
    const body = partnerBody(values);
    expect(body.addresses.map((address) => address.isDefault)).toEqual([false, true]);
    expect(body.addresses[0]).toMatchObject({ zipCode: null, number: null, country: 'BR' });
    expect(body.tags).toEqual(['vip', 'atacado']);
    expect(body.document).toBeNull();
    expect(body.birthDate).toBe('1990-05-01');
    expect(partnerBody({ ...values, personType: 'company' }).birthDate).toBeNull();
  });
});

const product = {
  id: 'x',
  kind: 'product',
  sku: 'P1',
  barcode: '7891234567895',
  name: 'Cabo',
  description: null,
  categoryId: null,
  brandId: null,
  unitId: 'un',
  costPrice: '10.0000',
  averageCost: '10.0000',
  salePrice: '25.90',
  promoPrice: null,
  promoStartsAt: null,
  promoEndsAt: null,
  markupPercent: null,
  controlsStock: true,
  minStock: '2.0000',
  maxStock: null,
  weightKg: null,
  widthCm: null,
  heightCm: null,
  depthCm: null,
  location: null,
  ncm: '85444200',
  cest: null,
  cfopDefault: '5102',
  origin: 0,
  cstCsosn: '102',
  serviceCode: null,
  warrantyDays: 90,
  allowFraction: false,
  tags: [],
  active: true,
} satisfies Product;

describe('product model', () => {
  it('round-trips a product through the form', () => {
    const values = productToValues(product);
    expect(values.salePrice).toBe('25,90');
    expect(productSchema.safeParse(values).success).toBe(true);
    const body = productBody(values, { viewCost: true });
    expect(body).toMatchObject({ sku: 'P1', salePrice: '25.90', costPrice: '10.0000', minStock: '2.0000', ncm: '85444200', warrantyDays: 90, origin: 0 });
  });

  it('does not send the cost without products.view_cost', () => {
    expect('costPrice' in productBody(productToValues(product), { viewCost: false })).toBe(false);
  });

  it('a service does not control stock', () => {
    const body = productBody({ ...productToValues(product), kind: 'service', serviceCode: '1401' }, { viewCost: true });
    expect(body).toMatchObject({ controlsStock: false, minStock: '0', maxStock: null, serviceCode: '1401' });
  });

  it('validates the fiscal codes and the stock limits', () => {
    const values = productToValues(product);
    expect(productSchema.safeParse({ ...values, ncm: '1234' }).success).toBe(false);
    expect(productSchema.safeParse({ ...values, barcode: '12' }).success).toBe(false);
    expect(productSchema.safeParse({ ...values, minStock: '10', maxStock: '5' }).success).toBe(false);
    expect(productSchema.safeParse({ ...values, salePrice: 'abc' }).success).toBe(false);
  });

  it('uses the promotional price only inside its period', () => {
    const now = new Date('2026-11-01T12:00:00Z');
    const promo = { salePrice: '100', promoPrice: '80', promoStartsAt: '2026-10-01T00:00:00Z', promoEndsAt: '2026-11-30T00:00:00Z' };
    expect(currentPrice(promo, now)).toEqual({ price: '80', promo: true });
    expect(currentPrice({ ...promo, promoEndsAt: '2026-10-31T00:00:00Z' }, now)).toEqual({ price: '100', promo: false });
    expect(currentPrice({ ...promo, promoPrice: null }, now).promo).toBe(false);
  });
});

describe('categories', () => {
  const node = (id: string, children: CategoryNode[] = []): CategoryNode => ({
    data: { id, parentId: null, name: id.toUpperCase(), slug: id, description: null, sortOrder: 0, active: true, imageUrl: null, imageThumbUrl: null },
    children,
  });
  const tree = [node('a', [node('b', [node('c')]), node('d')]), node('e')];

  it('flattens with the path and depth', () => {
    expect(flattenTree(tree).map((item) => `${item.path}:${item.depth}`)).toEqual(['A:0', 'A › B:1', 'A › B › C:2', 'A › D:1', 'E:0']);
  });

  it('finds a node and everything under it (not a parent of itself)', () => {
    expect([...subtreeIds(tree, 'b')]).toEqual(['b', 'c']);
    expect([...subtreeIds(tree, 'a')].sort()).toEqual(['a', 'b', 'c', 'd']);
  });
});

describe('CPF', () => {
  it('validates and masks', () => {
    expect(isValidCpf('52998224725')).toBe(true);
    expect(isValidCpf('52998224726')).toBe(false);
    expect(isValidCpf('11111111111')).toBe(false);
    expect(maskCpf('52998224725')).toBe('529.982.247-25');
  });
});
