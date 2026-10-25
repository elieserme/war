import type { BaseRecord } from "@refinedev/core";

import { productLabel, ReverseMovementButton, CountingCard } from "./stockExtras";
import type { ResourceDef, Values } from "../crud/types";

const warehouseLabel = (record: BaseRecord) => `${record.code} — ${record.name}`;

export const balances: ResourceDef = {
  name: "stock/balances",
  key: "balances",
  permission: "stock.read",
  route: "/stock/balances",
  listOnly: true,
  audited: false,
  canCreate: false,
  rowId: (record) => `${record.productId}:${record.warehouseId}`,
  fields: [],
  columns: [
    { field: "sku", width: 140 },
    { field: "name", flex: 2 },
    { field: "warehouseCode", width: 120 },
    { field: "quantity", type: "quantity", width: 120 },
    { field: "reserved", type: "quantity", width: 120 },
    { field: "available", type: "quantity", width: 120 },
    { field: "minStock", type: "quantity", width: 120 },
    { field: "averageCost", type: "money", width: 130 },
    { field: "lastMovementAt", type: "datetime", width: 160 },
  ],
  filters: [
    { name: "warehouseId", type: "ref", ref: "warehouses", refLabel: warehouseLabel },
    { name: "categoryId", type: "ref", ref: "product-categories", refLabel: (record) => String(record.name) },
    { name: "belowMin", type: "boolean" },
    { name: "nonZero", type: "boolean" },
  ],
};

export const movements: ResourceDef = {
  name: "stock/movements",
  key: "movements",
  permission: "stock.read",
  route: "/stock/movements",
  listOnly: true,
  audited: false,
  canCreate: false,
  search: false,
  fields: [],
  columns: [
    { field: "occurredAt", type: "datetime", width: 150 },
    { field: "sku", width: 120 },
    { field: "name", flex: 2 },
    { field: "warehouseCode", width: 110 },
    { field: "reason", type: "enum", enumName: "stockMovementReason", width: 170 },
    {
      field: "quantity",
      type: "quantity",
      width: 110,
      render: (record) => `${record.direction === "out" ? "−" : "+"}${Number(record.quantity).toLocaleString("pt-BR")}`,
    },
    { field: "unitCost", type: "money", width: 120 },
    { field: "balanceAfter", type: "quantity", width: 110 },
    { field: "createdBy", type: "user", width: 150 },
  ],
  filters: [
    { name: "productId", type: "ref", ref: "products", refLabel: productLabel },
    { name: "warehouseId", type: "ref", ref: "warehouses", refLabel: warehouseLabel },
    { name: "reason", type: "enum", enumName: "stockMovementReason" },
    { name: "direction", type: "enum", enumName: "stockDirection" },
    { name: "dateFrom", type: "date" },
    { name: "dateTo", type: "date" },
  ],
  rowActions: (record) => <ReverseMovementButton movement={record} />,
};

const draft = (record: Values) => record.status === "draft";

export const transfers: ResourceDef = {
  name: "stock/transfers",
  key: "transfers",
  permission: "stock.transfer",
  route: "/stock/transfers",
  fields: [
    { name: "code", type: "text", readOnly: true },
    { name: "status", type: "enum", enumName: "stockTransferStatus", readOnly: true },
    { name: "fromWarehouseId", type: "ref", ref: "warehouses", required: true, width: 6, refLabel: warehouseLabel },
    { name: "toWarehouseId", type: "ref", ref: "warehouses", required: true, width: 6, refLabel: warehouseLabel },
    { name: "completedAt", type: "datetime", readOnly: true },
    { name: "notes", type: "textarea", width: 12 },
    {
      name: "items",
      type: "array",
      newItem: () => ({ quantity: null }),
      fields: [
        { name: "productId", type: "ref", ref: "products", required: true, width: 8, refLabel: productLabel },
        { name: "quantity", type: "quantity", required: true, width: 4 },
      ],
    },
  ],
  columns: [
    { field: "code", width: 130 },
    { field: "fromWarehouseId" },
    { field: "toWarehouseId" },
    { field: "status", width: 130 },
    { field: "completedAt", width: 160 },
  ],
  filters: [{ name: "status", type: "enum", enumName: "stockTransferStatus" }],
  defaults: () => ({ items: [] }),
  sort: { field: "number", order: "desc" },
  titleField: "code",
  canEdit: draft,
  canDelete: draft,
  actions: [
    { key: "complete", label: "transfers.complete", path: "complete", variant: "contained", visible: draft, confirm: "transfers.completeConfirm" },
    { key: "cancel", label: "actions.cancel", path: "cancel", color: "error", visible: draft, confirm: "transfers.cancelConfirm" },
  ],
};

export const inventoryCounts: ResourceDef = {
  name: "inventory-counts",
  key: "inventoryCounts",
  permission: "stock.inventory",
  fields: [
    { name: "code", type: "text", readOnly: true },
    { name: "status", type: "enum", enumName: "inventoryCountStatus", readOnly: true },
    { name: "warehouseId", type: "ref", ref: "warehouses", required: true, width: 6, refLabel: warehouseLabel },
    { name: "scope", type: "enum", enumName: "inventoryScope", required: true, width: 6 },
    {
      name: "categoryId",
      type: "ref",
      ref: "product-categories",
      required: true,
      width: 6,
      refLabel: (record) => String(record.name),
      visible: (values) => values.scope === "category",
    },
    { name: "startedAt", type: "datetime", readOnly: true },
    { name: "closedAt", type: "datetime", readOnly: true },
    { name: "notes", type: "textarea", width: 12 },
    {
      name: "items",
      type: "array",
      hideInShow: true,
      visible: (values) => values.scope === "selected",
      newItem: () => ({}),
      fields: [{ name: "productId", type: "ref", ref: "products", required: true, width: 12, refLabel: productLabel }],
    },
  ],
  columns: [
    { field: "code", width: 130 },
    { field: "warehouseId" },
    { field: "scope" },
    { field: "status", width: 140 },
    { field: "startedAt", width: 160 },
    { field: "closedAt", width: 160 },
  ],
  filters: [{ name: "status", type: "enum", enumName: "inventoryCountStatus" }],
  defaults: () => ({ scope: "full", items: [] }),
  sort: { field: "number", order: "desc" },
  titleField: "code",
  canEdit: (record) => record.status === "open",
  canDelete: (record) => record.status === "open",
  actions: [
    { key: "start", label: "inventoryCounts.start", path: "start", variant: "contained", visible: (record) => record.status === "open", confirm: "inventoryCounts.startConfirm" },
    { key: "close", label: "inventoryCounts.close", path: "close", variant: "contained", color: "success", visible: (record) => record.status === "counting", confirm: "inventoryCounts.closeConfirm" },
    { key: "cancel", label: "actions.cancel", path: "cancel", color: "error", visible: (record) => ["open", "counting"].includes(String(record.status)), confirm: "inventoryCounts.cancelConfirm" },
  ],
  showExtra: (record, refresh) => <CountingCard count={record} refresh={refresh} />,
};
