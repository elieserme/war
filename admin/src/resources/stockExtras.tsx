import { useEffect, useState } from "react";
import { type BaseRecord, useInvalidate, useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";

import {
  Box,
  Button,
  Card,
  CardContent,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  IconButton,
  Stack,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  Tooltip,
  Typography,
} from "@mui/material";
import { UndoOutlined } from "@mui/icons-material";

import { DecimalInput } from "../components/inputs/DecimalInput";
import { RefSelect } from "../components/inputs/RefSelect";
import { RefName } from "../crud/display";
import type { Values } from "../crud/types";
import { request } from "../dataProvider";
import { formatQuantity } from "../format";
import { useCan } from "../history";

export const productLabel = (record: BaseRecord) => `${record.sku} — ${record.name}`;

/** Reverses a manual movement of the stock (POST /stock/movements/{id}/reverse). */
export const ReverseMovementButton = ({ movement }: { movement: Values }) => {
  const { t } = useTranslation();
  const canAdjust = useCan("stock.adjust");
  const invalidate = useInvalidate();
  const { open: notify } = useNotification();
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  // Only adjustments typed by someone are reversed; documents undo their own movements
  const reversible = ["adjustment", "loss", "internal_use", "initial"].includes(String(movement.reason)) && !movement.reversalOf;
  if (!canAdjust || !reversible) return null;

  const reverse = async () => {
    setBusy(true);
    try {
      await request(`/stock/movements/${movement.id}/reverse`, { method: "POST" });
      notify?.({ type: "success", message: t("movements.reversed") });
      await invalidate({ resource: "stock/movements", invalidates: ["list"] });
      setOpen(false);
    } catch (error) {
      notify?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <Tooltip title={t("movements.reverse")}>
        <IconButton size="small" onClick={() => setOpen(true)}>
          <UndoOutlined fontSize="small" />
        </IconButton>
      </Tooltip>
      <Dialog open={open} onClose={() => setOpen(false)}>
        <DialogTitle>{t("movements.reverse")}</DialogTitle>
        <DialogContent>
          <Typography>{t("movements.reverseConfirm", { sku: movement.sku, quantity: formatQuantity(movement.quantity) })}</Typography>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setOpen(false)} disabled={busy}>
            {t("buttons.cancel")}
          </Button>
          <Button color="error" variant="contained" disabled={busy} onClick={() => void reverse()}>
            {t("movements.reverse")}
          </Button>
        </DialogActions>
      </Dialog>
    </>
  );
};

/** While counting: the quantity found of each product (PUT /inventory-counts/{id}/items). */
export const CountingCard = ({ count, refresh }: { count: Values; refresh: () => unknown }) => {
  const { t } = useTranslation();
  const { open: notify } = useNotification();
  const counting = count.status === "counting";
  const items = (count.items as Values[]) ?? [];
  const [counted, setCounted] = useState<Record<string, string | null>>({});
  const [extra, setExtra] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setCounted(Object.fromEntries(items.map((item) => [String(item.productId), (item.countedQuantity as string | null) ?? null])));
    // The quantities typed are reset when the count is read again
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [count]);

  if (items.length === 0 && !counting) return null;

  const save = async () => {
    const changed = Object.entries(counted)
      .filter(([productId, quantity]) => quantity !== null && quantity !== (items.find((item) => item.productId === productId)?.countedQuantity ?? null))
      .map(([productId, countedQuantity]) => ({ productId, countedQuantity }));
    if (changed.length === 0) return;
    setBusy(true);
    try {
      await request(`/inventory-counts/${count.id}/items`, { method: "PUT", body: JSON.stringify({ items: changed }) });
      notify?.({ type: "success", message: t("inventoryCounts.saved") });
      setExtra(null);
      await refresh();
    } catch (error) {
      notify?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mb: 2 }}>
          <Typography variant="h6">{t("fields.items")}</Typography>
          {counting && (
            <Button variant="contained" disabled={busy} onClick={() => void save()}>
              {t("inventoryCounts.saveCounts")}
            </Button>
          )}
        </Stack>
        {counting && (
          <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
            {t("inventoryCounts.countingHelp")}
          </Typography>
        )}
        <Box sx={{ overflowX: "auto" }}>
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>{t("fields.productId")}</TableCell>
                {!counting && <TableCell align="right">{t("fields.expectedQuantity")}</TableCell>}
                <TableCell align="right">{t("fields.countedQuantity")}</TableCell>
                {!counting && <TableCell align="right">{t("fields.difference")}</TableCell>}
              </TableRow>
            </TableHead>
            <TableBody>
              {items.map((item) => (
                <TableRow key={String(item.productId)}>
                  <TableCell>
                    <RefName resource="products" id={item.productId} label={productLabel} />
                  </TableCell>
                  {!counting && <TableCell align="right">{formatQuantity(item.expectedQuantity)}</TableCell>}
                  <TableCell align="right" sx={{ width: 180 }}>
                    {counting ? (
                      <DecimalInput kind="quantity" size="small" value={counted[String(item.productId)] ?? null}
                        onChange={(value) => setCounted((current) => ({ ...current, [String(item.productId)]: value }))} />
                    ) : (
                      formatQuantity(item.countedQuantity)
                    )}
                  </TableCell>
                  {!counting && (
                    <TableCell align="right" sx={{ color: Number(item.difference) < 0 ? "error.main" : Number(item.difference) > 0 ? "success.main" : undefined }}>
                      {formatQuantity(item.difference)}
                    </TableCell>
                  )}
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Box>
        {counting && (
          <Stack direction={{ xs: "column", sm: "row" }} spacing={1} sx={{ mt: 2 }} alignItems={{ sm: "center" }}>
            <Box sx={{ flex: 1 }}>
              <RefSelect resource="products" label={t("inventoryCounts.addProduct")} value={extra} optionLabel={productLabel}
                filters={[{ field: "controlsStock", operator: "eq", value: true }]} onChange={(id) => setExtra(id)} />
            </Box>
            <Button disabled={!extra} onClick={() => {
              if (extra && !(extra in counted)) {
                setCounted((current) => ({ ...current, [extra]: "0" }));
                void request(`/inventory-counts/${count.id}/items`, { method: "PUT", body: JSON.stringify({ items: [{ productId: extra, countedQuantity: "0" }] }) })
                  .then(() => refresh())
                  .catch((error: Error) => notify?.({ type: "error", message: error.message }));
              }
              setExtra(null);
            }}>
              {t("inventoryCounts.addToCount")}
            </Button>
          </Stack>
        )}
      </CardContent>
    </Card>
  );
};
