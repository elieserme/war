// openapi.ts is a frozen reference. Prefer explicit contracts verified against backend.
import type {components} from './openapi';

/** A schema of the document: an answer (`Schema<'Store'>`) or a body (`Schema<'StoreInput'>`). */
export type Schema<Name extends keyof components['schemas']> = components['schemas'][Name];

export type UserView = Schema<'UserView'>;
export type CompanyView = Schema<'CompanyView'>;
export type CompanyAccess = Schema<'CompanyAccess'>;
export type AuthResponse = Schema<'AuthResponse'>;
export type MeResponse = Schema<'MeResponse'>;
export type SignInResult = Schema<'SignInResult'>;
export type MfaChallenge = Schema<'MfaChallenge'>;
export type Store = Schema<'Store'>;

/**
 * An error of the API (application/problem+json, 02 §8.2): `code` is what to decide on, `errors`
 * the messages of a 422 by field.
 */
export type Problem = Partial<Schema<'Problem'>> & {status: number};

/** A page of a list (02 §8.1): rows and the total of X-Total-Count. */
export interface Page<T> {
  rows: T[];
  total: number;
}

export type Product = Schema<'Product'>;
export type ProductImage = Schema<'ProductImage'>;
export type StockBalance = Schema<'StockBalance'>;
export type StockMovement = Schema<'StockMovement'>;

export type SalesOrder = Schema<'SalesOrder'>;
export type SalesOrderInput = Schema<'SalesOrderInput'>;
export type SalesItem = Schema<'SalesOrderItemInput'>;
export type SalesPayment = Schema<'SalesOrderPaymentInput'>;
export type SalesPrint = Schema<'SalesPrint'>;
export type FiscalDocument = Schema<'FiscalDocument'>;
export type NfceStation = Schema<'NFCeStation'>;
export type PaymentMethod = Schema<'PaymentMethod'>;
export type PaymentKind = PaymentMethod['kind'];
export type {CashSession} from './sessions';
export type FinancialAccount = Schema<'FinancialAccount'>;
export type Partner = Schema<'Partner'>;

export type ServiceOrder = Schema<'ServiceOrder'>;
export type ServiceOrderStatus = ServiceOrder['status'];
export type Priority = ServiceOrder['priority'];
export type ServiceLocation = ServiceOrder['serviceLocation'];
export type ServiceOrderEquipment = Schema<'ServiceOrderEquipment'>;
export type ServiceOrderItem = Schema<'ServiceOrderItem'>;
export type ServiceOrderAttachment = Schema<'ServiceOrderAttachment'>;
export type ServiceOrderPrint = Schema<'ServiceOrderPrint'>;
export type ServiceOrderQuestion = Schema<'ServiceOrderQuestion'>;
export type ServiceOrderAnswer = Schema<'ServiceOrderAnswer'>;
export type InvitationPreview = Schema<'InvitationPreview'>;
