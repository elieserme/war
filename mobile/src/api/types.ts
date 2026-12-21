// openapi.ts is a frozen reference. Prefer explicit contracts verified against backend.
import type {components} from './openapi';

/** A schema of the document: an answer (`Schema<'Store'>`) or a body (`Schema<'StoreInput'>`). */
export type Schema<Name extends keyof components['schemas']> = components['schemas'][Name];

export type { AuthResponse, CompanyAccess, CompanyView, MeResponse, MfaChallenge, SignInResult, UserView } from './identity';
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

export type SalesOrder = Schema<'SalesOrder'> & import('./payment-plan').ScheduleProposal;
export type { SalesOrderInput, SalesItem } from './sales-order';
export type {SalesPayment} from './payments';
export type SalesPrint = Omit<Schema<'SalesPrint'>, 'order'> & {
  order: Schema<'SalesPrint'>['order'] & Pick<SalesOrder, 'schedule'> & {scheduleApplied?: boolean};
};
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
export type {InvitationPreview} from './identity';
