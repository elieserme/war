import { useState } from "react";
import { useTranslation } from "react-i18next";

import { Alert, Box, Button, Stack, Typography } from "@mui/material";
import { CalculateOutlined } from "@mui/icons-material";

import type { FormTools, Values } from "../crud/types";
import { request } from "../dataProvider";
import { formatMoney } from "../format";

/** The totals of the sale being typed (POST /sales-orders/calculate), without saving it. */
export const SalesTotalsPreview = ({ form }: { form: FormTools }) => {
  const { t } = useTranslation();
  const [totals, setTotals] = useState<Values | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const calculate = async () => {
    setBusy(true);
    setError(null);
    try {
      const { payments: _payments, ...order } = form.getValues();
      setTotals(await request<Values>("/sales-orders/calculate", { method: "POST", body: JSON.stringify(order) }));
    } catch (failure) {
      setTotals(null);
      setError((failure as Error).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Stack direction={{ xs: "column", sm: "row" }} spacing={2} alignItems={{ sm: "center" }} justifyContent="flex-end" sx={{ mb: 2 }}>
      {totals && (
        <Box sx={{ display: "flex", gap: 3, flexWrap: "wrap" }}>
          {(["subtotal", "discountAmount", "total"] as const).map((key) => (
            <Box key={key}>
              <Typography variant="caption" color="text.secondary">
                {t(`fields.${key}`)}
              </Typography>
              <Typography variant={key === "total" ? "h6" : "body1"}>{formatMoney(totals[key])}</Typography>
            </Box>
          ))}
        </Box>
      )}
      {error && <Alert severity="warning">{error}</Alert>}
      <Button variant="outlined" startIcon={<CalculateOutlined />} disabled={busy} onClick={() => void calculate()}>
        {t("salesOrders.calculate")}
      </Button>
    </Stack>
  );
};
