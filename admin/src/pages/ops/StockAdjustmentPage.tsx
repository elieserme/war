import { useState } from "react";
import { useInvalidate, useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";
import { useNavigate } from "react-router-dom";

import { Alert, Box, Button, Card, CardContent, Stack, Typography } from "@mui/material";

import { FormFields } from "../../crud/FormFields";
import type { FieldDef, Values } from "../../crud/types";
import { ApiHttpError, request } from "../../dataProvider";
import { useCan } from "../../history";
import { productLabel } from "../../resources/stockExtras";

const FIELDS: FieldDef[] = [
  { name: "warehouseId", type: "ref", ref: "warehouses", required: true, width: 6, refLabel: (record) => `${record.code} — ${record.name}` },
  { name: "reason", type: "enum", enumName: "stockAdjustmentReason", required: true, width: 6 },
  {
    name: "items",
    type: "array",
    newItem: () => ({ direction: "in" }),
    fields: [
      { name: "productId", type: "ref", ref: "products", required: true, width: 6, refLabel: productLabel, refFilters: [{ field: "controlsStock", operator: "eq", value: true }] },
      { name: "newQuantity", type: "quantity", width: 3, help: "adjustments.newQuantityHelp" },
      { name: "direction", type: "enum", enumName: "stockDirection", width: 3, visible: (item) => item.newQuantity === null || item.newQuantity === undefined },
      { name: "quantity", type: "quantity", width: 3, visible: (item) => item.newQuantity === null || item.newQuantity === undefined },
      { name: "unitCost", type: "money", width: 3, help: "adjustments.unitCostHelp" },
      { name: "notes", type: "text", width: 6 },
    ],
  },
];

/** Stock adjustment: a counted quantity, or an entry or exit (POST /stock/adjustments, 04 §6). */
export const StockAdjustmentPage = () => {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const invalidate = useInvalidate();
  const canAdjust = useCan("stock.adjust");
  const { open } = useNotification();
  const [busy, setBusy] = useState(false);
  const { control, handleSubmit, formState, setError } = useForm<Values>({
    defaultValues: { warehouseId: null, reason: "adjustment", items: [{ direction: "in" }] },
  });

  const submit = async (values: Values) => {
    setBusy(true);
    try {
      // Loss and internal use only take exits, the initial balance only entries: the API decides by the reason
      const fixed = ["loss", "internal_use", "initial"].includes(String(values.reason));
      const items = ((values.items as Values[]) ?? []).map((item) => ({
        ...item,
        direction: fixed || (item.newQuantity !== null && item.newQuantity !== undefined) ? null : item.direction,
        quantity: item.newQuantity !== null && item.newQuantity !== undefined ? null : item.quantity,
      }));
      await request("/stock/adjustments", { method: "POST", body: JSON.stringify({ ...values, items }) });
      open?.({ type: "success", message: t("adjustments.done") });
      await invalidate({ resource: "stock/movements", invalidates: ["list"] });
      await invalidate({ resource: "stock/balances", invalidates: ["list"] });
      navigate("/stock/movements");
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
    <Card>
      <CardContent sx={{ p: 3 }}>
        <Typography variant="h5" sx={{ mb: 1 }}>
          {t("adjustments.title")}
        </Typography>
        <Typography variant="body2" color="text.secondary" sx={{ mb: 3 }}>
          {t("adjustments.help")}
        </Typography>
        {!canAdjust && <Alert severity="warning" sx={{ mb: 2 }}>{t("adjustments.forbidden")}</Alert>}
        <Box sx={{ maxWidth: 1000 }}>
          <FormFields fields={FIELDS} control={control as never} errors={formState.errors} scope="adjustments.fields" />
        </Box>
        <Stack direction="row" justifyContent="flex-end" sx={{ mt: 3 }}>
          <Button variant="contained" disabled={busy || !canAdjust} onClick={() => void handleSubmit(submit)()}>
            {t("adjustments.save")}
          </Button>
        </Stack>
      </CardContent>
    </Card>
  );
};
