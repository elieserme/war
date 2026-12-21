import type { SalesPayment } from './payments';

export interface SalesItem {
  id?: string;
  productId: string;
  variantId?: string | null;
  packageId?: string | null;
  quantity: string;
  unitPrice?: string | null;
  discountPercent?: string;
  discountAmount?: string;
  commissionPercent?: string;
  notes?: string | null;
  lots?: {
    code: string;
    quantity?: string;
    batchCode?: string | null;
    lotId?: string | null;
    expirationDate?: string | null;
    manufacturingDate?: string | null;
  }[];
}

export interface SalesOrderInput {
  conditions?: { paymentTermId: string | null; deliveryDate: string | null };
  id?: string;
  storeId: string;
  channel?: 'mobile' | 'desktop' | 'counter' | 'web' | 'pos' | 'phone' | 'online' | 'field';
  status?: string;
  items: SalesItem[];
  payments?: SalesPayment[];
  complete?: boolean;
  customerId?: string | null;
  customerName?: string | null;
  customerDocument?: string | null;
  warehouseId?: string | null;
  sellerId?: string | null;
  issueDate?: string | null;
  validUntil?: string | null;
  offlineAt?: string | null;
  provisionalCode?: string | null;
  discountPercent?: string;
  generalDiscountAmount?: string;
  freightAmount?: string;
  otherAmount?: string;
  notes?: string | null;
  internalNotes?: string | null;
  priceListId?: string | null;
}
