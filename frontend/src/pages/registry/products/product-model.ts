/** The product or service of the API (03 §5) and its form (strings; toBody makes the body). */
import { z } from 'zod';
import { decimalText, instantInput, parseDecimal } from '@/shared/format';
import { digits } from '@/shared/schemas';

export type ProductKind = 'product' | 'service';

export interface Product {
  id: string;
  kind: ProductKind;
  sku: string;
  barcode: string | null;
  name: string;
  description: string | null;
  categoryId: string | null;
  brandId: string | null;
  unitId: string;
  costPrice: string | null;
  averageCost: string | null;
  salePrice: string | null;
  promoPrice: string | null;
  promoStartsAt: string | null;
  promoEndsAt: string | null;
  markupPercent: string | null;
  controlsStock: boolean;
  minStock: string | null;
  maxStock: string | null;
  weightKg: string | null;
  widthCm: string | null;
  heightCm: string | null;
  depthCm: string | null;
  location: string | null;
  ncm: string | null;
  cest: string | null;
  cfopDefault: string | null;
  origin: number | null;
  cstCsosn: string | null;
  serviceCode: string | null;
  warrantyDays: number | null;
  allowFraction: boolean;
  /** none, serial or lot (04 §6.3) */
  tracking?: 'none' | 'serial' | 'lot';
  tags: string[];
  active: boolean;
  imageUrl?: string | null;
  imageThumbUrl?: string | null;
}

export interface ProductImage {
  id: string;
  altText: string | null;
  sortOrder: number;
  url: string;
  thumbUrl: string;
}

export interface StockBalance {
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  storeId: string;
  quantity: string;
  reserved: string;
  available: string;
  averageCost: string | null;
  minStock: string | null;
  lastMovementAt: string | null;
}

export const KINDS = [
  { value: 'product', label: 'Produto' },
  { value: 'service', label: 'Serviço' },
];

export const ORIGINS = [
  { value: '0', label: '0 - Nacional' },
  { value: '1', label: '1 - Estrangeira (importação direta)' },
  { value: '2', label: '2 - Estrangeira (mercado interno)' },
  { value: '3', label: '3 - Nacional, conteúdo importado de 40% a 70%' },
  { value: '4', label: '4 - Nacional, processos produtivos básicos' },
  { value: '5', label: '5 - Nacional, conteúdo importado até 40%' },
  { value: '6', label: '6 - Estrangeira (importação direta, sem similar)' },
  { value: '7', label: '7 - Estrangeira (mercado interno, sem similar)' },
  { value: '8', label: '8 - Nacional, conteúdo importado acima de 70%' },
];

export const PRODUCT_FIELDS: Record<string, string> = {
  kind: 'Tipo',
  sku: 'SKU',
  barcode: 'Código de barras',
  name: 'Nome',
  description: 'Descrição',
  categoryId: 'Categoria',
  brandId: 'Marca',
  unitId: 'Unidade',
  costPrice: 'Custo',
  salePrice: 'Preço de venda',
  promoPrice: 'Preço promocional',
  promoStartsAt: 'Início da promoção',
  promoEndsAt: 'Fim da promoção',
  markupPercent: 'Markup',
  controlsStock: 'Controla estoque',
  minStock: 'Estoque mínimo',
  maxStock: 'Estoque máximo',
  weightKg: 'Peso',
  widthCm: 'Largura',
  heightCm: 'Altura',
  depthCm: 'Profundidade',
  location: 'Localização',
  ncm: 'NCM',
  cest: 'CEST',
  cfopDefault: 'CFOP',
  origin: 'Origem',
  cstCsosn: 'CST/CSOSN',
  serviceCode: 'Código de serviço',
  warrantyDays: 'Garantia',
  allowFraction: 'Venda fracionada',
  tracking: 'Rastreamento',
  tags: 'Etiquetas',
  active: 'Situação',
};

const decimal = z.string().refine((value) => !value.trim() || parseDecimal(value) !== null, 'Valor inválido.');
const optionalDigits = (length: number, label: string) =>
  z.string().refine((value) => !value.trim() || digits(value).length === length, `${label} deve ter ${length} dígitos.`);

export const productSchema = z
  .object({
    kind: z.enum(['product', 'service']),
    sku: z.string().trim().min(1, 'Informe o SKU.').max(60),
    barcode: z.string().max(14).refine((value) => !value || /^\d{8,14}$/.test(value), 'De 8 a 14 dígitos.'),
    name: z.string().trim().min(1, 'Informe o nome.').max(255),
    description: z.string().max(5000),
    categoryId: z.string(),
    brandId: z.string(),
    unitId: z.string().min(1, 'Escolha a unidade.'),
    costPrice: decimal,
    salePrice: decimal,
    promoPrice: decimal,
    promoStartsAt: z.string(),
    promoEndsAt: z.string(),
    markupPercent: decimal,
    controlsStock: z.boolean(),
    minStock: decimal,
    maxStock: decimal,
    weightKg: decimal,
    widthCm: decimal,
    heightCm: decimal,
    depthCm: decimal,
    location: z.string().max(100),
    ncm: optionalDigits(8, 'O NCM'),
    cest: optionalDigits(7, 'O CEST'),
    cfopDefault: optionalDigits(4, 'O CFOP'),
    origin: z.string(),
    cstCsosn: z.string().max(4),
    serviceCode: z.string().max(10),
    warrantyDays: z.string().refine((value) => !value || /^\d+$/.test(value), 'Em dias, um número inteiro.'),
    allowFraction: z.boolean(),
    tracking: z.enum(['none', 'serial', 'lot']),
    tags: z.string(),
    active: z.boolean(),
  })
  .superRefine((value, ctx) => {
    if (value.promoPrice.trim() && value.promoStartsAt && value.promoEndsAt && value.promoEndsAt < value.promoStartsAt) {
      ctx.addIssue({ code: 'custom', path: ['promoEndsAt'], message: 'O fim deve ser depois do início.' });
    }
    const min = parseDecimal(value.minStock);
    const max = parseDecimal(value.maxStock);
    if (min !== null && max !== null && Number(max) < Number(min)) {
      ctx.addIssue({ code: 'custom', path: ['maxStock'], message: 'O máximo deve ser maior que o mínimo.' });
    }
    if (value.kind === 'product' && value.tracking !== 'none' && !value.controlsStock) {
      ctx.addIssue({ code: 'custom', path: ['tracking'], message: 'Só um produto que controla estoque é rastreado.' });
    }
    if (value.kind === 'product' && value.tracking === 'serial' && value.allowFraction) {
      ctx.addIssue({ code: 'custom', path: ['tracking'], message: 'Um produto rastreado por série não vende fração.' });
    }
  });

export type ProductValues = z.infer<typeof productSchema>;

const text = (value: string | null | undefined) => value ?? '';

export function productToValues(product?: Product | null, defaults: Partial<ProductValues> = {}): ProductValues {
  return {
    kind: product?.kind ?? 'product',
    sku: text(product?.sku),
    barcode: text(product?.barcode),
    name: text(product?.name),
    description: text(product?.description),
    categoryId: text(product?.categoryId),
    brandId: text(product?.brandId),
    unitId: text(product?.unitId),
    costPrice: decimalText(product?.costPrice),
    salePrice: decimalText(product?.salePrice),
    promoPrice: decimalText(product?.promoPrice),
    promoStartsAt: instantInput(product?.promoStartsAt),
    promoEndsAt: instantInput(product?.promoEndsAt),
    markupPercent: decimalText(product?.markupPercent),
    controlsStock: product?.controlsStock ?? true,
    minStock: decimalText(product?.minStock),
    maxStock: decimalText(product?.maxStock),
    weightKg: decimalText(product?.weightKg),
    widthCm: decimalText(product?.widthCm),
    heightCm: decimalText(product?.heightCm),
    depthCm: decimalText(product?.depthCm),
    location: text(product?.location),
    ncm: text(product?.ncm),
    cest: text(product?.cest),
    cfopDefault: text(product?.cfopDefault),
    origin: product?.origin != null ? String(product.origin) : '0',
    cstCsosn: text(product?.cstCsosn),
    serviceCode: text(product?.serviceCode),
    warrantyDays: product?.warrantyDays != null ? String(product.warrantyDays) : '',
    allowFraction: product?.allowFraction ?? false,
    tracking: product?.tracking ?? 'none',
    tags: (product?.tags ?? []).join(', '),
    active: product?.active ?? true,
    ...defaults,
  };
}

const optional = (value: string) => (value.trim() ? value.trim() : null);
const instant = (value: string) => (value ? new Date(value).toISOString() : null);

/**
 * The body of POST/PUT /products. Without products.view_cost the cost is not sent (the API
 * keeps it); a service never controls stock.
 */
export function valuesToBody(values: ProductValues, { viewCost }: { viewCost: boolean }): Omit<Product, 'id' | 'averageCost'> & { costPrice?: string | null } {
  const service = values.kind === 'service';
  const promo = parseDecimal(values.promoPrice);
  const body = {
    kind: values.kind,
    sku: values.sku.trim(),
    barcode: optional(values.barcode),
    name: values.name.trim(),
    description: optional(values.description),
    categoryId: optional(values.categoryId),
    brandId: optional(values.brandId),
    unitId: values.unitId,
    costPrice: parseDecimal(values.costPrice) ?? '0',
    salePrice: parseDecimal(values.salePrice) ?? '0',
    promoPrice: promo,
    promoStartsAt: promo ? instant(values.promoStartsAt) : null,
    promoEndsAt: promo ? instant(values.promoEndsAt) : null,
    markupPercent: parseDecimal(values.markupPercent),
    controlsStock: service ? false : values.controlsStock,
    minStock: service ? '0' : (parseDecimal(values.minStock) ?? '0'),
    maxStock: service ? null : parseDecimal(values.maxStock),
    weightKg: parseDecimal(values.weightKg),
    widthCm: parseDecimal(values.widthCm),
    heightCm: parseDecimal(values.heightCm),
    depthCm: parseDecimal(values.depthCm),
    location: optional(values.location),
    ncm: optional(digits(values.ncm)),
    cest: optional(digits(values.cest)),
    cfopDefault: optional(digits(values.cfopDefault)),
    origin: Number(values.origin || 0),
    cstCsosn: optional(values.cstCsosn),
    serviceCode: service ? optional(values.serviceCode) : null,
    warrantyDays: values.warrantyDays ? Number(values.warrantyDays) : null,
    allowFraction: values.allowFraction,
    tracking: service || !values.controlsStock ? 'none' : values.tracking,
    tags: [...new Set(values.tags.split(',').map((tag) => tag.trim()).filter(Boolean))],
    active: values.active,
  };
  if (!viewCost) delete (body as { costPrice?: string }).costPrice;
  return body;
}

/** The price a sale uses now: the promotional one inside its period. */
export function currentPrice(product: Pick<Product, 'salePrice' | 'promoPrice' | 'promoStartsAt' | 'promoEndsAt'>, now = new Date()): { price: string | null; promo: boolean } {
  const inPromo =
    !!product.promoPrice &&
    (!product.promoStartsAt || new Date(product.promoStartsAt) <= now) &&
    (!product.promoEndsAt || new Date(product.promoEndsAt) >= now);
  return inPromo ? { price: product.promoPrice, promo: true } : { price: product.salePrice, promo: false };
}
