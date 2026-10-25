import type { BaseRecord } from "@refinedev/core";

import type { FieldDef, ResourceDef, Values } from "../crud/types";
import { today } from "../format";
import { AccountStatement, InstallmentsCard } from "./financeExtras";

const active: FieldDef = { name: "active", type: "boolean", width: 3 };
const nameLabel = (record: BaseRecord) => String(record.name);
const categoryLabel = (record: BaseRecord) => [record.code, record.name].filter(Boolean).join(" — ");

export const paymentMethods: ResourceDef = {
  name: "payment-methods",
  key: "paymentMethods",
  permission: "payment_methods",
  fields: [
    { name: "name", type: "text", required: true, width: 6 },
    { name: "kind", type: "enum", enumName: "paymentMethodKind", required: true, width: 3 },
    { name: "sortOrder", type: "integer", required: true, width: 3 },
    { name: "financialAccountId", type: "ref", ref: "financial-accounts", width: 6, refLabel: nameLabel, help: "paymentMethods.accountHelp" },
    { name: "feePercent", type: "percent", required: true, width: 3 },
    { name: "daysToSettle", type: "integer", required: true, width: 3 },
    { name: "maxInstallments", type: "integer", required: true, width: 3 },
    { name: "generatesReceivable", type: "boolean", width: 3, help: "paymentMethods.receivableHelp" },
    { name: "allowsChange", type: "boolean", width: 3 },
    { name: "availableInPos", type: "boolean", width: 3 },
    active,
  ],
  columns: [
    { field: "name", flex: 2 },
    { field: "kind" },
    { field: "financialAccountId" },
    { field: "feePercent", width: 110 },
    { field: "daysToSettle", width: 100 },
    { field: "active", width: 90 },
  ],
  filters: [{ name: "active", type: "boolean" }],
  defaults: () => ({ kind: "pix", sortOrder: 0, feePercent: "0", daysToSettle: 0, maxInstallments: 1, generatesReceivable: false, allowsChange: false, availableInPos: true, active: true }),
  sort: { field: "sortOrder", order: "asc" },
};

export const paymentTerms: ResourceDef = {
  name: "payment-terms",
  key: "paymentTerms",
  permission: "payment_terms",
  fields: [
    { name: "name", type: "text", required: true, width: 8, help: "paymentTerms.nameHelp" },
    active,
    {
      name: "installments",
      type: "array",
      help: "paymentTerms.installmentsHelp",
      newItem: () => ({ days: 30, percent: null }),
      format: (value) =>
        ((value as Values[]) ?? []).map((item) => `${item.days} dias (${String(item.percent).replace(".", ",")}%)`).join(" · ") || "—",
      fields: [
        { name: "days", type: "integer", required: true, width: 6 },
        { name: "percent", type: "percent", required: true, width: 6 },
      ],
    },
  ],
  columns: [
    { field: "name", flex: 2 },
    {
      field: "installments",
      sortable: false,
      flex: 2,
      render: (record) => ((record.installments as Values[]) ?? []).map((item) => item.days).join(" / "),
    },
    { field: "active", width: 90 },
  ],
  defaults: () => ({ active: true, installments: [{ days: 0, percent: "100" }] }),
};

export const financialAccounts: ResourceDef = {
  name: "financial-accounts",
  key: "financialAccounts",
  permission: "financial_accounts",
  fields: [
    { name: "name", type: "text", required: true, width: 6 },
    { name: "kind", type: "enum", enumName: "financialAccountKind", required: true, width: 3 },
    { name: "color", type: "color", width: 3 },
    { name: "storeId", type: "ref", ref: "stores", width: 6, refLabel: nameLabel },
    { name: "bankCode", type: "text", width: 2 },
    { name: "bankName", type: "text", width: 4 },
    { name: "agency", type: "text", width: 3 },
    { name: "accountNumber", type: "text", width: 3 },
    { name: "pixKey", type: "text", width: 6 },
    { name: "openingBalance", type: "money", required: true, width: 3, help: "financialAccounts.openingHelp" },
    { name: "openingDate", type: "date", required: true, width: 3 },
    { name: "currentBalance", type: "money", readOnly: true },
    active,
  ],
  columns: [
    { field: "name", flex: 2 },
    { field: "kind" },
    { field: "bankName" },
    { field: "currentBalance", width: 150 },
    { field: "active", width: 90 },
  ],
  filters: [{ name: "active", type: "boolean" }],
  defaults: () => ({ kind: "checking", openingBalance: "0", openingDate: today(), active: true }),
  sort: { field: "name", order: "asc" },
  showExtra: (record) => <AccountStatement id={String(record.id)} />,
};

export const financialCategories: ResourceDef = {
  name: "financial-categories",
  key: "financialCategories",
  permission: "financial_categories",
  fields: [
    { name: "code", type: "text", width: 3, help: "financialCategories.codeHelp" },
    { name: "name", type: "text", required: true, width: 9 },
    { name: "kind", type: "enum", enumName: "financialCategoryKind", required: true, width: 4 },
    { name: "parentId", type: "ref", ref: "financial-categories", width: 4, refLabel: categoryLabel },
    { name: "dreGroup", type: "enum", enumName: "dreGroup", width: 4, help: "financialCategories.dreHelp" },
    { name: "isSystem", type: "boolean", readOnly: true },
    active,
  ],
  columns: [
    { field: "code", width: 110 },
    { field: "name", flex: 2 },
    { field: "kind", width: 120 },
    { field: "dreGroup" },
    { field: "active", width: 90 },
  ],
  filters: [
    { name: "kind", type: "enum", enumName: "financialCategoryKind" },
    { name: "active", type: "boolean" },
  ],
  defaults: () => ({ kind: "expense", active: true }),
  sort: { field: "code", order: "asc" },
  canDelete: (record) => !record.isSystem,
  titleField: (record) => categoryLabel(record as BaseRecord),
};

export const costCenters: ResourceDef = {
  name: "cost-centers",
  key: "costCenters",
  permission: "cost_centers",
  fields: [
    { name: "code", type: "text", width: 3 },
    { name: "name", type: "text", required: true, width: 6 },
    active,
  ],
  columns: [{ field: "code", width: 120 }, { field: "name", flex: 2 }, { field: "active", width: 90 }],
  defaults: () => ({ active: true }),
};

const titleEditable = (record: Values) => record.status === "open" && record.sourceType === "manual" && !Number(record.paidAmount);

export const financialTitles: ResourceDef = {
  name: "financial-titles",
  key: "financialTitles",
  permission: "financial_titles",
  fields: [
    { name: "code", type: "text", readOnly: true },
    { name: "status", type: "enum", enumName: "financialTitleStatus", readOnly: true },
    { name: "kind", type: "enum", enumName: "financialTitleKind", required: true, width: 3, createOnly: true },
    { name: "description", type: "text", required: true, width: 9 },
    { name: "partnerId", type: "ref", ref: "partners", width: 6, refLabel: nameLabel },
    {
      name: "categoryId",
      type: "ref",
      ref: "financial-categories",
      required: true,
      width: 6,
      refLabel: categoryLabel,
    },
    { name: "costCenterId", type: "ref", ref: "cost-centers", width: 4, refLabel: nameLabel },
    { name: "storeId", type: "ref", ref: "stores", width: 4, refLabel: nameLabel },
    { name: "documentNumber", type: "text", width: 4 },
    { name: "issueDate", type: "date", required: true, width: 3 },
    { name: "competenceDate", type: "date", width: 3, help: "financialTitles.competenceHelp" },
    { name: "totalAmount", type: "money", required: true, width: 3 },
    { name: "paidAmount", type: "money", readOnly: true },
    { name: "sourceType", type: "enum", enumName: "sourceType", readOnly: true },
    { name: "paymentTermId", type: "ref", ref: "payment-terms", width: 6, refLabel: nameLabel, help: "financialTitles.termHelp", hideInShow: true },
    { name: "firstDueDate", type: "date", width: 3, hideInShow: true, help: "financialTitles.firstDueHelp" },
    { name: "cancelReason", type: "text", readOnly: true, visible: (record) => !!record.cancelReason },
    { name: "notes", type: "textarea", width: 12 },
    {
      name: "installments",
      type: "array",
      hideInShow: true,
      help: "financialTitles.installmentsHelp",
      visible: (values) => !values.paymentTermId,
      newItem: () => ({ dueDate: today(), amount: null }),
      fields: [
        { name: "dueDate", type: "date", required: true, width: 4 },
        { name: "amount", type: "money", required: true, width: 4 },
        { name: "paymentMethodId", type: "ref", ref: "payment-methods", width: 4, refLabel: nameLabel },
      ],
    },
  ],
  columns: [
    { field: "code", width: 120 },
    { field: "kind", width: 110 },
    { field: "description", flex: 2 },
    { field: "partnerId" },
    { field: "issueDate", width: 120 },
    { field: "totalAmount", width: 130 },
    { field: "status", width: 140 },
  ],
  filters: [
    { name: "kind", type: "enum", enumName: "financialTitleKind" },
    { name: "status", type: "enum", enumName: "financialTitleStatus" },
    { name: "partnerId", type: "ref", ref: "partners", refLabel: nameLabel },
    { name: "overdue", type: "boolean" },
  ],
  defaults: () => ({ kind: "payable", issueDate: today(), installments: [] }),
  sort: { field: "issueDate", order: "desc" },
  titleField: "code",
  canEdit: titleEditable,
  canDelete: titleEditable,
  actions: [
    {
      key: "cancel",
      label: "actions.cancel",
      path: "cancel",
      color: "error",
      permission: "financial_titles.cancel",
      visible: (record) => record.status === "open" && record.sourceType === "manual",
      fields: [{ name: "reason", type: "textarea", required: true, width: 12 }],
    },
  ],
  showExtra: (record, refresh) => <InstallmentsCard title={record} refresh={refresh} />,
};

export const financialTransfers: ResourceDef = {
  name: "financial-transfers",
  key: "financialTransfers",
  permission: "financial_transfers",
  fields: [
    { name: "fromAccountId", type: "ref", ref: "financial-accounts", required: true, width: 6, refLabel: nameLabel },
    { name: "toAccountId", type: "ref", ref: "financial-accounts", required: true, width: 6, refLabel: nameLabel },
    { name: "amount", type: "money", required: true, width: 4 },
    { name: "transferDate", type: "date", required: true, width: 4 },
    { name: "description", type: "text", width: 12 },
  ],
  columns: [
    { field: "transferDate", width: 130 },
    { field: "fromAccountId" },
    { field: "toAccountId" },
    { field: "amount", width: 140 },
    { field: "description", flex: 2 },
  ],
  defaults: () => ({ transferDate: today() }),
  sort: { field: "transferDate", order: "desc" },
  canEdit: false,
  titleField: (record) => String(record.description ?? ""),
};

export const financialTransactions: ResourceDef = {
  name: "financial-transactions",
  key: "financialTransactions",
  permission: "financial_transactions",
  audited: false,
  search: false,
  fields: [
    { name: "accountId", type: "ref", ref: "financial-accounts", required: true, width: 6, refLabel: nameLabel },
    { name: "direction", type: "enum", enumName: "direction", required: true, width: 3 },
    { name: "amount", type: "money", required: true, width: 3 },
    { name: "transactionDate", type: "date", width: 3 },
    { name: "description", type: "text", required: true, width: 9 },
    { name: "categoryId", type: "ref", ref: "financial-categories", required: true, width: 4, refLabel: categoryLabel },
    { name: "costCenterId", type: "ref", ref: "cost-centers", width: 4, refLabel: nameLabel },
    { name: "partnerId", type: "ref", ref: "partners", width: 4, refLabel: nameLabel },
    { name: "kind", type: "enum", enumName: "financialTransactionKind", readOnly: true },
    { name: "balanceAfter", type: "money", readOnly: true },
    { name: "interestAmount", type: "money", readOnly: true, visible: (record) => Number(record.interestAmount) > 0 },
    { name: "fineAmount", type: "money", readOnly: true, visible: (record) => Number(record.fineAmount) > 0 },
    { name: "discountAmount", type: "money", readOnly: true, visible: (record) => Number(record.discountAmount) > 0 },
    { name: "createdBy", type: "user", readOnly: true },
    { name: "createdAt", type: "datetime", readOnly: true },
    { name: "reversedAt", type: "datetime", readOnly: true, visible: (record) => !!record.reversedAt },
  ],
  columns: [
    { field: "transactionDate", width: 120 },
    { field: "accountId" },
    { field: "description", flex: 2 },
    { field: "kind", width: 150 },
    {
      field: "amount",
      width: 140,
      render: (record) => `${record.direction === "debit" ? "−" : "+"} ${Number(record.amount).toLocaleString("pt-BR", { style: "currency", currency: "BRL" })}`,
    },
    { field: "reversedAt", width: 150 },
  ],
  filters: [
    { name: "accountId", type: "ref", ref: "financial-accounts", refLabel: nameLabel },
    { name: "kind", type: "enum", enumName: "financialTransactionKind" },
    { name: "direction", type: "enum", enumName: "direction" },
    { name: "dateFrom", type: "date" },
    { name: "dateTo", type: "date" },
  ],
  defaults: () => ({ direction: "debit", transactionDate: today() }),
  canEdit: false,
  canDelete: false,
  titleField: "description",
  actions: [
    {
      key: "reverse",
      label: "financialTransactions.reverse",
      path: "reverse",
      color: "error",
      permission: "financial_transactions.reverse",
      visible: (record) => !record.reversedAt && record.kind !== "reversal",
      fields: [{ name: "description", type: "text", width: 12 }],
    },
  ],
};
