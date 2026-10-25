import { useState } from "react";
import { useCustom, useInvalidate, useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";

import {
  Box,
  Button,
  Card,
  CardContent,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  Grid,
  Stack,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  TextField,
  Typography,
} from "@mui/material";

import { Detail } from "../crud/CrudShow";
import { EnumChip, RefName } from "../crud/display";
import { FormFields } from "../crud/FormFields";
import type { FieldDef, Values } from "../crud/types";
import { ApiHttpError, request } from "../dataProvider";
import { formatDate, formatMoney, today } from "../format";
import { useCan } from "../history";

interface Statement {
  openingBalance: string;
  credits: string;
  debits: string;
  closingBalance: string;
  transactions: Values[];
}

const daysAgo = (days: number) => {
  const date = new Date();
  date.setDate(date.getDate() - days);
  return date.toISOString().slice(0, 10);
};

/** The statement of the account between two dates (GET /financial-accounts/{id}/statement). */
export const AccountStatement = ({ id }: { id: string }) => {
  const { t } = useTranslation();
  const canRead = useCan("financial_transactions.read");
  const [dateFrom, setDateFrom] = useState(daysAgo(29));
  const [dateTo, setDateTo] = useState(today());
  const { data, isLoading } = useCustom<Statement>({
    url: `/financial-accounts/${id}/statement`,
    method: "get",
    config: { query: { dateFrom, dateTo } },
    queryOptions: { enabled: canRead && !!dateFrom && !!dateTo },
  });
  if (!canRead) return null;
  const statement = data?.data;

  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Stack direction={{ xs: "column", sm: "row" }} justifyContent="space-between" spacing={2} sx={{ mb: 2 }}>
          <Typography variant="h6">{t("financialAccounts.statement")}</Typography>
          <Stack direction="row" spacing={1}>
            <TextField type="date" label={t("fields.dateFrom")} InputLabelProps={{ shrink: true }} value={dateFrom} onChange={(e) => setDateFrom(e.target.value)} />
            <TextField type="date" label={t("fields.dateTo")} InputLabelProps={{ shrink: true }} value={dateTo} onChange={(e) => setDateTo(e.target.value)} />
          </Stack>
        </Stack>
        {isLoading && <Typography color="text.secondary">{t("loading")}</Typography>}
        {statement && (
          <>
            <Grid container spacing={2} sx={{ mb: 2 }}>
              {(["openingBalance", "credits", "debits", "closingBalance"] as const).map((key) => (
                <Grid item xs={6} md={3} key={key}>
                  <Detail label={t(`financialAccounts.${key}`)}>{formatMoney(statement[key])}</Detail>
                </Grid>
              ))}
            </Grid>
            <Box sx={{ overflowX: "auto" }}>
              <Table size="small">
                <TableHead>
                  <TableRow>
                    <TableCell>{t("fields.transactionDate")}</TableCell>
                    <TableCell>{t("fields.description")}</TableCell>
                    <TableCell>{t("fields.kind")}</TableCell>
                    <TableCell align="right">{t("fields.amount")}</TableCell>
                    <TableCell align="right">{t("fields.balanceAfter")}</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {statement.transactions.map((row) => (
                    <TableRow key={String(row.id)} sx={{ opacity: row.reversedAt ? 0.5 : 1 }}>
                      <TableCell>{formatDate(row.transactionDate)}</TableCell>
                      <TableCell>{String(row.description ?? "")}</TableCell>
                      <TableCell>
                        <EnumChip enumName="financialTransactionKind" value={row.kind} />
                      </TableCell>
                      <TableCell align="right" sx={{ color: row.direction === "debit" ? "error.main" : "success.main" }}>
                        {row.direction === "debit" ? "−" : "+"} {formatMoney(row.amount)}
                      </TableCell>
                      <TableCell align="right">{formatMoney(row.balanceAfter)}</TableCell>
                    </TableRow>
                  ))}
                  {statement.transactions.length === 0 && (
                    <TableRow>
                      <TableCell colSpan={5}>{t("financialAccounts.noTransactions")}</TableCell>
                    </TableRow>
                  )}
                </TableBody>
              </Table>
            </Box>
          </>
        )}
      </CardContent>
    </Card>
  );
};

export const SETTLE_FIELDS: FieldDef[] = [
  { name: "accountId", type: "ref", ref: "financial-accounts", required: true, width: 6, refLabel: (record) => String(record.name) },
  { name: "paymentMethodId", type: "ref", ref: "payment-methods", width: 6, refLabel: (record) => String(record.name) },
  { name: "paidAt", type: "date", width: 4 },
  { name: "amount", type: "money", width: 4, help: "installments.amountHelp" },
  { name: "interest", type: "money", width: 4 },
  { name: "fine", type: "money", width: 4 },
  { name: "discount", type: "money", width: 4 },
];

type SettleDialogProps = {
  installment: Values;
  onClose: () => void;
  onDone: () => unknown;
};

/** Settles one installment (POST /financial-installments/{id}/settle). */
export const SettleDialog = ({ installment, onClose, onDone }: SettleDialogProps) => {
  const { t } = useTranslation();
  const invalidate = useInvalidate();
  const { open } = useNotification();
  const [busy, setBusy] = useState(false);
  const { control, handleSubmit, formState, setError } = useForm<Values>({
    defaultValues: { paidAt: today(), amount: installment.remaining ?? null, paymentMethodId: installment.paymentMethodId ?? null },
  });

  const submit = async (values: Values) => {
    setBusy(true);
    try {
      await request(`/financial-installments/${installment.id}/settle`, { method: "POST", body: JSON.stringify(values) });
      open?.({ type: "success", message: t("installments.settled") });
      await invalidate({ resource: "financial-installments", invalidates: ["list"] });
      await invalidate({ resource: "financial-titles", invalidates: ["list", "detail"] });
      onClose();
      await onDone();
    } catch (error) {
      if (error instanceof ApiHttpError && error.errors) {
        Object.entries(error.errors).forEach(([field, messages]) => setError(field, { message: messages.join(" ") }));
      }
      open?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onClose={busy ? undefined : onClose} fullWidth maxWidth="sm">
      <DialogTitle>
        {t("installments.settle")} — {String(installment.titleCode ?? "")} {installment.installmentNumber ? `${installment.installmentNumber}/${installment.installmentsCount}` : ""}
      </DialogTitle>
      <DialogContent dividers>
        <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
          {t("installments.remainingIs", { amount: formatMoney(installment.remaining), date: formatDate(installment.dueDate) })}
        </Typography>
        <FormFields fields={SETTLE_FIELDS} control={control as never} errors={formState.errors} scope="installments.fields" />
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose} disabled={busy}>
          {t("buttons.cancel")}
        </Button>
        <Button variant="contained" disabled={busy} onClick={() => void handleSubmit(submit)()}>
          {t("installments.settle")}
        </Button>
      </DialogActions>
    </Dialog>
  );
};

/** The installments of a title with their settlements. */
export const InstallmentsCard = ({ title, refresh }: { title: Values; refresh: () => unknown }) => {
  const { t } = useTranslation();
  const canSettle = useCan("financial_titles.settle");
  const [settling, setSettling] = useState<Values | null>(null);
  const installments = (title.installments as Values[]) ?? [];

  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Typography variant="h6" sx={{ mb: 2 }}>
          {t("fields.installments")}
        </Typography>
        <Box sx={{ overflowX: "auto" }}>
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>#</TableCell>
                <TableCell>{t("fields.dueDate")}</TableCell>
                <TableCell>{t("fields.paymentMethodId")}</TableCell>
                <TableCell align="right">{t("fields.amount")}</TableCell>
                <TableCell align="right">{t("fields.paidAmount")}</TableCell>
                <TableCell align="right">{t("fields.remaining")}</TableCell>
                <TableCell>{t("fields.paidAt")}</TableCell>
                <TableCell>{t("fields.status")}</TableCell>
                <TableCell />
              </TableRow>
            </TableHead>
            <TableBody>
              {installments.map((installment) => (
                <TableRow key={String(installment.id)}>
                  <TableCell>{`${installment.installmentNumber}/${installment.installmentsCount}`}</TableCell>
                  <TableCell sx={{ color: installment.overdue ? "error.main" : undefined }}>{formatDate(installment.dueDate)}</TableCell>
                  <TableCell>
                    <RefName resource="payment-methods" id={installment.paymentMethodId} label={(record) => String(record.name)} />
                  </TableCell>
                  <TableCell align="right">{formatMoney(installment.amount)}</TableCell>
                  <TableCell align="right">{formatMoney(installment.paidAmount)}</TableCell>
                  <TableCell align="right">{formatMoney(installment.remaining)}</TableCell>
                  <TableCell>{formatDate(installment.paidAt)}</TableCell>
                  <TableCell>
                    <EnumChip enumName="financialInstallmentStatus" value={installment.status} />
                  </TableCell>
                  <TableCell align="right">
                    {canSettle && ["open", "partial"].includes(String(installment.status)) && title.status !== "cancelled" && (
                      <Button size="small" onClick={() => setSettling({ ...installment, titleCode: title.code })}>
                        {t("installments.settle")}
                      </Button>
                    )}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Box>
      </CardContent>
      {settling && <SettleDialog installment={settling} onClose={() => setSettling(null)} onDone={refresh} />}
    </Card>
  );
};
