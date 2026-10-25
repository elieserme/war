import { useState } from "react";
import { type BaseRecord, useInvalidate, useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";

import { Button, Dialog, DialogActions, DialogContent, DialogTitle, Typography } from "@mui/material";
import { PaidOutlined } from "@mui/icons-material";

import { RefName } from "../crud/display";
import { FormFields } from "../crud/FormFields";
import type { ResourceDef, Values } from "../crud/types";
import { request } from "../dataProvider";
import { formatMoney, today } from "../format";
import { useCan } from "../history";
import { SETTLE_FIELDS, SettleDialog } from "./financeExtras";

const nameLabel = (record: BaseRecord) => String(record.name);
const openInstallment = (record: Values) => ["open", "partial"].includes(String(record.status));

const SettleButton = ({ installment }: { installment: Values }) => {
  const { t } = useTranslation();
  const canSettle = useCan("financial_titles.settle");
  const invalidate = useInvalidate();
  const [open, setOpen] = useState(false);
  if (!canSettle || !openInstallment(installment)) return null;
  return (
    <>
      <Button size="small" onClick={() => setOpen(true)}>
        {t("installments.settle")}
      </Button>
      {open && (
        <SettleDialog installment={installment} onClose={() => setOpen(false)}
          onDone={() => invalidate({ resource: "financial-installments", invalidates: ["list"] })} />
      )}
    </>
  );
};

/** Settles the selected installments at once, each by what is left (POST /financial-installments/settle-batch). */
const BatchSettleButton = ({ selected, clear }: { selected: Values[]; clear: () => void }) => {
  const { t } = useTranslation();
  const canSettle = useCan("financial_titles.settle");
  const invalidate = useInvalidate();
  const { open: notify } = useNotification();
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const { control, handleSubmit, formState } = useForm<Values>({ defaultValues: { paidAt: today() } });
  const payable = selected.filter(openInstallment);
  if (!canSettle || payable.length === 0) return null;
  const total = payable.reduce((sum, each) => sum + Number(each.remaining ?? 0), 0);

  const submit = async (values: Values) => {
    setBusy(true);
    try {
      await request("/financial-installments/settle-batch", {
        method: "POST",
        body: JSON.stringify({ ...values, items: payable.map((each) => ({ installmentId: each.id, amount: each.remaining })) }),
      });
      notify?.({ type: "success", message: t("installments.batchSettled", { count: payable.length }) });
      await invalidate({ resource: "financial-installments", invalidates: ["list"] });
      setOpen(false);
      clear();
    } catch (error) {
      notify?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <Button variant="contained" startIcon={<PaidOutlined />} onClick={() => setOpen(true)}>
        {t("installments.batchSettle", { count: payable.length })}
      </Button>
      <Dialog open={open} onClose={() => setOpen(false)} fullWidth maxWidth="sm">
        <DialogTitle>{t("installments.batchSettle", { count: payable.length })}</DialogTitle>
        <DialogContent dividers>
          <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
            {t("installments.batchHelp", { total: formatMoney(total) })}
          </Typography>
          <FormFields fields={SETTLE_FIELDS.filter((field) => ["accountId", "paymentMethodId", "paidAt"].includes(field.name))}
            control={control as never} errors={formState.errors} scope="installments.fields" />
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setOpen(false)} disabled={busy}>
            {t("buttons.cancel")}
          </Button>
          <Button variant="contained" disabled={busy} onClick={() => void handleSubmit(submit)()}>
            {t("installments.settle")}
          </Button>
        </DialogActions>
      </Dialog>
    </>
  );
};

export const installments: ResourceDef = {
  name: "financial-installments",
  key: "installments",
  permission: "financial_titles.read",
  route: "/financial-installments",
  listOnly: true,
  audited: false,
  canCreate: false,
  fields: [],
  columns: [
    { field: "dueDate", type: "date", width: 120, render: undefined },
    { field: "titleCode", width: 120, render: (record) => <RefName resource="financial-titles" id={record.titleId} label={(title) => String(title.code)} /> },
    { field: "kind", type: "enum", enumName: "financialTitleKind", width: 110 },
    { field: "description", flex: 2 },
    { field: "partnerName", flex: 1 },
    { field: "installmentNumber", width: 90, render: (record) => `${record.installmentNumber}/${record.installmentsCount}` },
    { field: "amount", type: "money", width: 130 },
    { field: "remaining", type: "money", width: 130 },
    { field: "status", type: "enum", enumName: "financialInstallmentStatus", width: 140 },
  ],
  filters: [
    { name: "kind", type: "enum", enumName: "financialTitleKind" },
    { name: "status", type: "enum", enumName: "financialInstallmentStatus" },
    { name: "partnerId", type: "ref", ref: "partners", refLabel: nameLabel },
    { name: "overdue", type: "boolean" },
    { name: "dueFrom", type: "date" },
    { name: "dueTo", type: "date" },
  ],
  rowActions: (record) => <SettleButton installment={record} />,
  selection: (selected, clear) => <BatchSettleButton selected={selected} clear={clear} />,
};

const sessionOpen = (record: Values) => record.status === "open";

export const cashSessions: ResourceDef = {
  name: "cash-sessions",
  key: "cashSessions",
  permission: "cash_sessions",
  // The API lists the user's own sessions to anyone; operators and supervisors use it
  menuPermissions: ["cash_sessions.open", "cash_sessions.read_all"],
  audited: false,
  search: false,
  canCreate: false,
  canEdit: false,
  canDelete: false,
  fields: [
    { name: "storeId", type: "ref", ref: "stores", readOnly: true, refLabel: nameLabel },
    { name: "financialAccountId", type: "ref", ref: "financial-accounts", readOnly: true, refLabel: nameLabel },
    { name: "operatorId", type: "user", readOnly: true },
    { name: "status", type: "enum", enumName: "cashSessionStatus", readOnly: true },
    { name: "openedAt", type: "datetime", readOnly: true },
    { name: "openingAmount", type: "money", readOnly: true },
    { name: "closedAt", type: "datetime", readOnly: true },
    { name: "closingAmountExpected", type: "money", readOnly: true },
    { name: "closingAmountDeclared", type: "money", readOnly: true },
    { name: "difference", type: "money", readOnly: true },
    { name: "notes", type: "textarea", readOnly: true },
    {
      name: "closingSummary",
      type: "array",
      readOnly: true,
      fields: [
        { name: "name", type: "text" },
        { name: "amount", type: "money" },
      ],
    },
  ],
  columns: [
    { field: "openedAt", width: 160 },
    { field: "storeId" },
    { field: "operatorId" },
    { field: "openingAmount", width: 130 },
    { field: "closedAt", width: 160 },
    { field: "difference", width: 130 },
    { field: "status", width: 120 },
  ],
  filters: [
    { name: "status", type: "enum", enumName: "cashSessionStatus" },
    { name: "storeId", type: "ref", ref: "stores", refLabel: nameLabel },
    { name: "operatorId", type: "user" },
  ],
  titleField: (record) => String(record.openedAt ?? "").slice(0, 10).split("-").reverse().join("/"),
  actions: [
    {
      key: "supply",
      label: "cashSessions.supply",
      path: "supply",
      permission: "cash_sessions.open",
      visible: sessionOpen,
      fields: [
        { name: "amount", type: "money", required: true, width: 6 },
        { name: "description", type: "text", width: 12 },
      ],
    },
    {
      key: "withdrawal",
      label: "cashSessions.withdrawal",
      path: "withdrawal",
      permission: "cash_sessions.open",
      visible: sessionOpen,
      fields: [
        { name: "amount", type: "money", required: true, width: 6 },
        { name: "description", type: "text", width: 12 },
      ],
    },
    {
      key: "close",
      label: "cashSessions.close",
      path: "close",
      variant: "contained",
      permission: "cash_sessions.close",
      visible: sessionOpen,
      fields: [
        { name: "closingAmountDeclared", type: "money", required: true, width: 6, help: "cashSessions.declaredHelp" },
        { name: "notes", type: "textarea", width: 12 },
      ],
    },
  ],
};
