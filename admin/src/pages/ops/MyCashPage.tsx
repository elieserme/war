import { useEffect, useState } from "react";
import { useCustom, useGetIdentity, useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";
import { Link } from "react-router-dom";

import { Alert, Box, Button, Card, CardContent, Grid, Stack, Table, TableBody, TableCell, TableRow, Typography } from "@mui/material";

import type { Identity } from "../../authProvider";
import { RefSelect } from "../../components/inputs/RefSelect";
import { ActionBar } from "../../crud/ActionBar";
import { Detail } from "../../crud/CrudShow";
import { FormFields } from "../../crud/FormFields";
import type { Values } from "../../crud/types";
import { ApiHttpError, request } from "../../dataProvider";
import { formatDateTime, formatMoney } from "../../format";
import { useCan } from "../../history";
import { cashSessions } from "../../resources/operations";

const STORE_KEY = "admin.cash.storeId";

interface Summary {
  openingAmount: string;
  cashSales: string;
  supplies: string;
  withdrawals: string;
  expected: string;
  methods: { paymentMethodId: string; name: string; amount: string }[];
}

/** The cash session of the user in a store: open, supply, withdraw and close (04 §8). */
export const MyCashPage = () => {
  const { t } = useTranslation();
  const { data: identity } = useGetIdentity<Identity & { defaultStoreId?: string }>();
  const canOpen = useCan("cash_sessions.open");
  const { open: notify } = useNotification();
  const [storeId, setStoreId] = useState<string | null>(() => {
    try {
      return localStorage.getItem(STORE_KEY);
    } catch {
      return null;
    }
  });
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    try {
      if (storeId) localStorage.setItem(STORE_KEY, storeId);
    } catch {
      // The store is chosen again next time
    }
  }, [storeId]);

  const current = useCustom<Values>({
    url: "/cash-sessions/current",
    method: "get",
    config: { query: { storeId } },
    queryOptions: { enabled: !!storeId, retry: false },
    errorNotification: false,
  });
  const session = current.isError ? null : current.data?.data;

  const { control, handleSubmit, formState, setError } = useForm<Values>({ defaultValues: { openingAmount: "0" } });
  // The summary of an open session refetches with it (same invalidation of ActionBar)
  const refresh = async () => {
    await current.refetch();
  };

  const openSession = async (values: Values) => {
    setBusy(true);
    try {
      await request("/cash-sessions/open", { method: "POST", body: JSON.stringify({ ...values, storeId }) });
      notify?.({ type: "success", message: t("cashSessions.opened") });
      await refresh();
    } catch (error) {
      if (error instanceof ApiHttpError && error.errors) {
        Object.entries(error.errors).forEach(([field, messages]) => setError(field, { message: messages.join(" ") }));
      }
      notify?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  return (
    <Box>
      <Stack direction={{ xs: "column", sm: "row" }} justifyContent="space-between" spacing={2} sx={{ mb: 3 }}>
        <Box>
          <Typography variant="h5">{t("cashSessions.mine")}</Typography>
          <Typography variant="body2" color="text.secondary">
            {t("cashSessions.mineHelp", { name: identity?.name ?? "" })}
          </Typography>
        </Box>
        <Button component={Link} to="/cash-sessions">
          {t("cashSessions.titles.list")}
        </Button>
      </Stack>

      <Card>
        <CardContent sx={{ p: 3 }}>
          <Box sx={{ maxWidth: 400, mb: 3 }}>
            <RefSelect resource="stores" label={t("fields.storeId")} value={storeId} optionLabel={(record) => String(record.name)}
              onChange={(id) => setStoreId(id)} />
          </Box>

          {!storeId && <Alert severity="info">{t("cashSessions.chooseStore")}</Alert>}

          {storeId && current.isLoading && <Typography color="text.secondary">{t("loading")}</Typography>}

          {storeId && !current.isLoading && !session && (
            canOpen ? (
              <Box sx={{ maxWidth: 640 }}>
                <Typography variant="h6" sx={{ mb: 2 }}>
                  {t("cashSessions.open")}
                </Typography>
                <FormFields
                  control={control as never}
                  errors={formState.errors}
                  scope="cashSessions.fields"
                  fields={[
                    { name: "financialAccountId", type: "ref", ref: "financial-accounts", required: true, width: 6, refLabel: (record) => String(record.name), refFilters: [{ field: "kind", operator: "eq", value: "cash" }] },
                    { name: "openingAmount", type: "money", width: 6 },
                    { name: "fromAccountId", type: "ref", ref: "financial-accounts", width: 12, refLabel: (record) => String(record.name), help: "cashSessions.fromHelp" },
                  ]}
                />
                <Button variant="contained" sx={{ mt: 2 }} disabled={busy} onClick={() => void handleSubmit(openSession)()}>
                  {t("cashSessions.open")}
                </Button>
              </Box>
            ) : (
              <Alert severity="warning">{t("cashSessions.cannotOpen")}</Alert>
            )
          )}

          {session && (
            <Stack spacing={3}>
              <Alert severity="success">{t("cashSessions.isOpen", { date: formatDateTime(session.openedAt) })}</Alert>
              <ActionBar def={cashSessions} record={session} refresh={refresh} />
              <SessionSummary id={String(session.id)} />
            </Stack>
          )}
        </CardContent>
      </Card>
    </Box>
  );
};

/** The figures of an open session: mounted only while there is one. */
const SessionSummary = ({ id }: { id: string }) => {
  const { t } = useTranslation();
  const summary = useCustom<Summary>({ url: `/cash-sessions/${id}/summary`, method: "get", errorNotification: false });
  const figures = summary.data?.data;
  return (
    <>
      {figures && (
        <Grid container spacing={2}>
          {(["openingAmount", "cashSales", "supplies", "withdrawals", "expected"] as const).map((key) => (
            <Grid item xs={6} md={2.4} key={key}>
              <Detail label={t(`cashSessions.summary.${key}`)}>{formatMoney(figures[key])}</Detail>
            </Grid>
          ))}
        </Grid>
      )}
      {figures && figures.methods.length > 0 && (
        <Box>
          <Typography variant="subtitle1" fontWeight={600} sx={{ mb: 1 }}>
            {t("cashSessions.byMethod")}
          </Typography>
          <Table size="small" sx={{ maxWidth: 480 }}>
            <TableBody>
              {figures.methods.map((method) => (
                <TableRow key={method.paymentMethodId}>
                  <TableCell>{method.name}</TableCell>
                  <TableCell align="right">{formatMoney(method.amount)}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Box>
      )}
    </>
  );
};
