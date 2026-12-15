/** The routes of the app (07 §4: the "Rota" column). */

/** Signed out. */
export type AuthStackParams = {
  SignIn: undefined;
  ForgotPassword: {email?: string} | undefined;
};

/** Signed in: the stack inside the drawer. */
export type AppStackParams = {
  Home: undefined;
  Profile: undefined;
  Settings: undefined;
  SelectCompany: undefined;
  SelectStore: undefined;
  About: undefined;
  /** The items made here that did not reach the system (13 §5.4) */
  SyncQueue: undefined;
  /** q: a code the scanner did not find, as the search; pick: a tap adds the product to the sale */
  Stock: {q?: string; pick?: boolean} | undefined;
  /** returnTo: the code read goes back to that screen as scanned (a serial number, a part) */
  Scan: {pick?: boolean; returnTo?: ScanTarget} | undefined;
  /** name: the title while the product loads */
  Product: {id: string; name?: string};
  /** short: the lines without stock of a 409, by the key of the line; scanned: a lot read for a line */
  Cart: {short?: Record<string, string>; scanned?: Scanned} | undefined;
  /** returnTo: the customer chosen goes to the new service order, not to the sale */
  CustomerPicker: {returnTo?: 'ServiceOrderNew'} | undefined;
  Payment: undefined;
  OpenCash: undefined;
  CashSession: undefined;
  ChangePassword: undefined;
  /** The certificate A1 of the NFC-e in contingência off-line (13 §4.6) */
  Certificate: undefined;
  Sessions: undefined;
  /** local: kept on the device with a provisional code, not sent yet (13 §4.1) */
  /** nfce: the NFC-e goes with the sale (asked here when sent, or in the outbox when kept, 13 §4.5) */
  SaleDone: {id: string; quote?: boolean; change?: string; local?: boolean; nfce?: boolean};
  ServiceOrders: undefined;
  ServiceOrderNew: {customer?: {id: string; name: string}; scanned?: Scanned} | undefined;
  /** done: the order was just opened or delivered (the receipt to share) */
  ServiceOrder: {id: string; code?: string; done?: 'created' | 'delivered'};
  ServiceOrderItems: {id: string; scanned?: Scanned};
  ServiceOrderComplete: {id: string};
  ServiceOrderDeliver: {id: string};
  /** Lotes e séries (04 §6.3): q, a code to look for */
  Lots: {q?: string} | undefined;
  /** code: the title while the lot loads */
  Lot: {id: string; code?: string};
};

export type ScanTarget = 'ServiceOrderNew' | 'ServiceOrderItems' | 'Cart';
/** A code read by the scanner; at tells two reads of the same code apart */
export type Scanned = {code: string; at: number};
