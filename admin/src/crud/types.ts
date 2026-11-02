import type { BaseRecord, CrudFilter } from "@refinedev/core";
import type { ReactNode } from "react";

export type FieldType =
  | "text"
  | "textarea"
  | "integer"
  | "decimal"
  | "money"
  | "percent"
  | "quantity"
  | "boolean"
  | "date"
  | "datetime"
  | "enum"
  | "ref"
  | "user"
  | "tags"
  | "phone"
  | "document"
  | "cnpj"
  | "cep"
  | "color"
  | "array"
  | "signature";

export type Values = Record<string, unknown>;

export interface FormTools {
  getValues: () => Values;
  setValue: (name: string, value: unknown) => void;
}

/** A field of a resource: the form input, the column of the list and the line of the detail. */
export interface FieldDef {
  name: string;
  type: FieldType;
  /** Translation key of the label; by default `{resource}.fields.{name}`, then `fields.{name}`. */
  label?: string;
  required?: boolean;
  /** Enum of GET /enums (type enum). */
  enumName?: string;
  /** The values, when the enum is not one of GET /enums. */
  options?: { value: string; label: string }[];
  /** Only these values of the enum. */
  enumOnly?: string[];
  /** Resource of the record chosen (type ref). */
  ref?: string;
  refLabel?: (record: BaseRecord) => string;
  refFilters?: CrudFilter[];
  /** Fields of each item (type array). */
  fields?: FieldDef[];
  newItem?: () => Values;
  /** Only shown, never edited (computed by the API). */
  readOnly?: boolean;
  /** Left out of the form (but shown in the detail). */
  hideInForm?: boolean;
  /** Left out of the detail. */
  hideInShow?: boolean;
  /** Width in the form grid (of 12). */
  width?: number;
  /** Translation key of a help text. */
  help?: string;
  /** The field only applies to some records (the values of the form, or the record shown). */
  visible?: (values: Values) => boolean;
  /** How the value is shown, when not by its type. */
  format?: (value: unknown, record: Values) => ReactNode;
  /** Also editable after the record is created. */
  createOnly?: boolean;
}

export interface ColumnDef {
  field: string;
  /** Translation key; by default the label of the field of the same name. */
  label?: string;
  width?: number;
  flex?: number;
  sortable?: boolean;
  /** How the value is shown, when not by the type of the field. */
  render?: (record: Values) => ReactNode;
  /** The type when the column is not a field of the form. */
  type?: FieldType;
  enumName?: string;
  ref?: string;
}

/** An action on a record (POST /{resource}/{id}/{path}), with an optional form. */
export interface ActionDef {
  key: string;
  /** Translation key of the button. */
  label: string;
  path: string | ((record: Values) => string);
  method?: "POST" | "PUT";
  permission?: string;
  color?: "primary" | "secondary" | "success" | "error" | "warning" | "info" | "inherit";
  variant?: "contained" | "outlined" | "text";
  icon?: ReactNode;
  visible?: (record: Values) => boolean;
  /** Fields of the form of the dialog; without them, a confirmation. */
  fields?: FieldDef[];
  /** Values the form starts with. */
  initial?: (record: Values) => Values;
  /** Translation key of the confirmation (actions without fields). */
  confirm?: string;
  /** Where to go after: the record the API answered (a new receipt, a copy). */
  navigateTo?: (result: Values, record: Values) => string;
  /** Translation key of the success message. */
  success?: string;
  /** The body sent, when not the values of the form. */
  body?: (values: Values, record: Values) => unknown;
}

export interface FilterDef {
  name: string;
  type: "enum" | "ref" | "date" | "boolean" | "text" | "user";
  label?: string;
  enumName?: string;
  ref?: string;
  refLabel?: (record: BaseRecord) => string;
}

export interface ResourceDef {
  /** Route segment and API path, e.g. "payment-methods" or "stock/transfers". */
  name: string;
  /** Key of the texts in the locale, e.g. "paymentMethods". */
  key: string;
  /** Prefix of the permissions, e.g. "payment_methods" (04 §2.1). */
  permission: string;
  /** Any of these shows the entry in the menu; by default the read permission. */
  menuPermissions?: string[];
  /** Route of the pages, by default /{name}. */
  route?: string;
  fields: FieldDef[];
  columns: ColumnDef[];
  filters?: FilterDef[];
  /** Search by `q`. */
  search?: boolean;
  /** Initial values of a new record. */
  defaults?: () => Values;
  /** The API keeps a trash and revisions of the resource. */
  audited?: boolean;
  /** Can be created, edited and deleted from the panel. */
  canCreate?: boolean;
  canEdit?: boolean | ((record: Values) => boolean);
  canDelete?: boolean | ((record: Values) => boolean);
  actions?: ActionDef[];
  /** Field shown as the title of the detail. */
  titleField?: string | ((record: Values) => string);
  /** Tabs of the detail after "Dados"; each one mounts, and loads its data, only when opened. */
  tabs?: ShowTab[];
  /** Extra cards in the detail, after the data. */
  showExtra?: (record: Values, refresh: () => unknown) => ReactNode;
  /** Extra cards in the edit page. */
  editExtra?: (record: Values, refresh: () => unknown) => ReactNode;
  /** Fields of the history (key → translation key); by default the fields of the form. */
  historyFields?: string[];
  /** Initial sorting of the list. */
  sort?: { field: string; order: "asc" | "desc" };
  /** Extra buttons of the list header. */
  listButtons?: ReactNode;
  /** Extra actions in each row of the list. */
  rowActions?: (record: Values) => ReactNode;
  /** Links of the detail (print, board...). */
  links?: { label: string; to: (record: Values) => string; icon?: ReactNode }[];
  /** Rows can be selected; the buttons for the selected rows. */
  selection?: (selected: Values[], clear: () => void) => ReactNode;
  /** Only a list: no detail, create or edit pages. */
  listOnly?: boolean;
  /** Id of a row of a list without ids (balances). */
  rowId?: (record: Values) => string;
  /** Tools above the fields of the form (e.g. fill a partner from its CNPJ). */
  formTools?: (form: FormTools) => ReactNode;
  /** Changes the values before they are sent (create and update). */
  toApi?: (values: Values) => Values;
}

/** A tab of the detail of a record (ResourceDef.tabs). */
export interface ShowTab {
  key: string;
  /** Translation key of the label. */
  label: string;
  visible?: (record: Values) => boolean;
  render: (record: Values, refresh: () => unknown) => ReactNode;
}
