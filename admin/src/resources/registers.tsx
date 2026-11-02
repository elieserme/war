import type { ResourceDef } from "../crud/types";
import { formatCnpj } from "../shared/documents";
import { formatCpf } from "../format";
import { ImageUpload } from "../components/ImageUpload";
import { BulkPriceButton, CnpjLookup, PartnerSummary, ProductImages, ProductStock } from "./registerExtras";

const active = { name: "active", type: "boolean" as const, width: 3 };

const document = (value: unknown) => {
  const text = String(value ?? "");
  return text.length === 11 ? formatCpf(text) : text ? formatCnpj(text) : "—";
};

export const units: ResourceDef = {
  name: "units",
  key: "units",
  permission: "units",
  fields: [
    { name: "code", type: "text", required: true, width: 3, help: "units.codeHelp" },
    { name: "description", type: "text", required: true, width: 6 },
    { name: "decimals", type: "integer", required: true, width: 3, help: "units.decimalsHelp" },
  ],
  columns: [{ field: "code", width: 120 }, { field: "description" }, { field: "decimals", width: 140 }],
  defaults: () => ({ decimals: 0 }),
  titleField: "code",
};

export const partners: ResourceDef = {
  name: "partners",
  key: "partners",
  permission: "partners",
  fields: [
    { name: "personType", type: "enum", required: true, width: 3 },
    { name: "document", type: "document", width: 3, format: document, help: "partners.documentHelp" },
    { name: "name", type: "text", required: true, width: 6 },
    { name: "tradeName", type: "text", width: 6 },
    { name: "code", type: "text", width: 3 },
    { name: "birthDate", type: "date", width: 3, visible: (values) => values.personType === "individual" },
    { name: "ieIndicator", type: "enum", required: true, width: 4 },
    { name: "stateRegistration", type: "text", width: 4 },
    { name: "municipalRegistration", type: "text", width: 4 },
    { name: "email", type: "text", width: 6 },
    { name: "phone", type: "phone", width: 3 },
    { name: "mobile", type: "phone", width: 3 },
    { name: "whatsapp", type: "phone", width: 3 },
    { name: "isCustomer", type: "boolean", width: 3 },
    { name: "isSupplier", type: "boolean", width: 3 },
    active,
    { name: "creditLimit", type: "money", required: true, width: 4 },
    { name: "defaultPaymentTermId", type: "ref", ref: "payment-terms", width: 4 },
    { name: "tags", type: "tags", width: 4 },
    { name: "notes", type: "textarea", width: 12 },
    {
      name: "addresses",
      type: "array",
      newItem: () => ({ kind: "main", country: "BR", isDefault: false }),
      fields: [
        { name: "kind", type: "enum", enumName: "addressKind", required: true, width: 3 },
        { name: "zipCode", type: "cep", width: 3 },
        { name: "street", type: "text", required: true, width: 6 },
        { name: "number", type: "text", width: 2 },
        { name: "complement", type: "text", width: 4 },
        { name: "district", type: "text", width: 6 },
        { name: "city", type: "text", required: true, width: 5 },
        { name: "state", type: "enum", enumName: "state", required: true, width: 3 },
        { name: "country", type: "text", required: true, width: 2 },
        { name: "isDefault", type: "boolean", width: 2 },
      ],
    },
    {
      name: "contacts",
      type: "array",
      newItem: () => ({}),
      fields: [
        { name: "name", type: "text", required: true, width: 4 },
        { name: "role", type: "text", width: 4 },
        { name: "email", type: "text", width: 4 },
        { name: "phone", type: "phone", width: 4 },
        { name: "notes", type: "text", width: 8 },
      ],
    },
  ],
  columns: [
    { field: "name", flex: 2 },
    { field: "document", width: 190, render: (record) => document(record.document) },
    { field: "phone", width: 150 },
    { field: "isCustomer", width: 110 },
    { field: "isSupplier", width: 120 },
    { field: "active", width: 90 },
  ],
  filters: [
    { name: "isCustomer", type: "boolean" },
    { name: "isSupplier", type: "boolean" },
    { name: "active", type: "boolean" },
  ],
  defaults: () => ({
    personType: "company",
    ieIndicator: "non_contributor",
    isCustomer: true,
    isSupplier: false,
    active: true,
    creditLimit: "0",
    tags: [],
    addresses: [],
    contacts: [],
  }),
  sort: { field: "name", order: "asc" },
  formTools: (form) => <CnpjLookup form={form} />,
  showExtra: (record) => <PartnerSummary id={String(record.id)} />,
  historyFields: ["name", "tradeName", "document", "email", "phone", "mobile", "isCustomer", "isSupplier", "creditLimit", "active"],
};

export const categories: ResourceDef = {
  name: "product-categories",
  key: "categories",
  permission: "categories",
  fields: [
    { name: "name", type: "text", required: true, width: 6 },
    { name: "parentId", type: "ref", ref: "product-categories", width: 6, refLabel: (record) => String(record.name) },
    { name: "slug", type: "text", width: 6, help: "categories.slugHelp" },
    { name: "sortOrder", type: "integer", required: true, width: 3 },
    active,
    { name: "description", type: "textarea", width: 12 },
  ],
  columns: [
    {
      field: "imageThumbUrl",
      label: "fields.image",
      width: 80,
      sortable: false,
      render: (record) =>
        record.imageThumbUrl ? <img src={String(record.imageThumbUrl)} alt="" style={{ width: 36, height: 36, objectFit: "cover", borderRadius: 6 }} /> : null,
    },
    { field: "name", flex: 2 },
    { field: "parentId" },
    { field: "sortOrder", width: 100 },
    { field: "active", width: 90 },
  ],
  filters: [{ name: "active", type: "boolean" }],
  defaults: () => ({ sortOrder: 0, active: true }),
  sort: { field: "name", order: "asc" },
  showExtra: (record, refresh) => (
    <ImageUpload path={`/product-categories/${record.id}/image`} imageUrl={record.imageUrl as string | null} onChanged={refresh} />
  ),
};

export const products: ResourceDef = {
  name: "products",
  key: "products",
  permission: "products",
  fields: [
    { name: "kind", type: "enum", enumName: "productKind", required: true, width: 3 },
    { name: "sku", type: "text", required: true, width: 3 },
    { name: "barcode", type: "text", width: 3 },
    { name: "unitId", type: "ref", ref: "units", required: true, width: 3, refLabel: (record) => `${record.code} — ${record.description}` },
    { name: "name", type: "text", required: true, width: 8 },
    { name: "categoryId", type: "ref", ref: "product-categories", width: 4, refLabel: (record) => String(record.name) },
    { name: "brandId", type: "ref", ref: "brands", width: 4, refLabel: (record) => String(record.name) },
    { name: "salePrice", type: "money", required: true, width: 4 },
    { name: "costPrice", type: "money", width: 4 },
    { name: "averageCost", type: "money", readOnly: true },
    { name: "markupPercent", type: "percent", width: 4 },
    { name: "promoPrice", type: "money", width: 4 },
    { name: "promoStartsAt", type: "datetime", width: 4 },
    { name: "promoEndsAt", type: "datetime", width: 4 },
    { name: "controlsStock", type: "boolean", width: 3 },
    { name: "allowFraction", type: "boolean", width: 3 },
    active,
    { name: "warrantyDays", type: "integer", width: 3 },
    { name: "minStock", type: "quantity", required: true, width: 3 },
    { name: "maxStock", type: "quantity", width: 3 },
    { name: "location", type: "text", width: 6 },
    { name: "weightKg", type: "decimal", width: 3 },
    { name: "widthCm", type: "decimal", width: 3 },
    { name: "heightCm", type: "decimal", width: 3 },
    { name: "depthCm", type: "decimal", width: 3 },
    { name: "ncm", type: "text", width: 3 },
    { name: "cest", type: "text", width: 3 },
    { name: "cfopDefault", type: "text", width: 3 },
    { name: "cstCsosn", type: "text", width: 3 },
    { name: "origin", type: "enum", enumName: "productOrigin", required: true, width: 6 },
    { name: "serviceCode", type: "text", width: 6, visible: (values) => values.kind === "service" },
    { name: "tags", type: "tags", width: 12 },
    { name: "description", type: "textarea", width: 12 },
  ],
  columns: [
    {
      field: "imageThumbUrl",
      label: "fields.image",
      width: 80,
      sortable: false,
      render: (record) =>
        record.imageThumbUrl ? <img src={String(record.imageThumbUrl)} alt="" style={{ width: 36, height: 36, objectFit: "cover", borderRadius: 6 }} /> : null,
    },
    { field: "sku", width: 140 },
    { field: "name", flex: 2 },
    { field: "categoryId" },
    { field: "salePrice", width: 130 },
    { field: "active", width: 90 },
  ],
  filters: [
    { name: "kind", type: "enum", enumName: "productKind" },
    { name: "categoryId", type: "ref", ref: "product-categories", refLabel: (record) => String(record.name) },
    { name: "lowStock", type: "boolean" },
    { name: "active", type: "boolean" },
  ],
  defaults: () => ({ kind: "product", controlsStock: true, allowFraction: false, active: true, minStock: "0", origin: 0, tags: [] }),
  sort: { field: "name", order: "asc" },
  listButtons: <BulkPriceButton />,
  tabs: [
    { key: "images", label: "products.tabs.images", render: (record, refresh) => <ProductImages record={record} refresh={refresh} /> },
    { key: "stock", label: "products.tabs.stock", visible: (record) => !!record.controlsStock, render: (record) => <ProductStock record={record} /> },
  ],
  historyFields: ["sku", "name", "salePrice", "costPrice", "promoPrice", "minStock", "maxStock", "active"],
};

export const warehouses: ResourceDef = {
  name: "warehouses",
  key: "warehouses",
  permission: "warehouses",
  fields: [
    { name: "code", type: "text", required: true, width: 3 },
    { name: "name", type: "text", required: true, width: 5 },
    { name: "storeId", type: "ref", ref: "stores", required: true, width: 4, refLabel: (record) => String(record.name) },
    { name: "isDefault", type: "boolean", width: 4, help: "warehouses.defaultHelp" },
    { name: "allowSale", type: "boolean", width: 4 },
    { name: "active", type: "boolean", width: 4 },
  ],
  columns: [
    { field: "code", width: 120 },
    { field: "name", flex: 2 },
    { field: "storeId" },
    { field: "isDefault", width: 100 },
    { field: "active", width: 90 },
  ],
  defaults: () => ({ isDefault: false, allowSale: true, active: true }),
};
