import { useState } from "react";
import { useNotification } from "@refinedev/core";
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
  Grid,
  Stack,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  Typography,
} from "@mui/material";
import { DrawOutlined } from "@mui/icons-material";

import { SignaturePad } from "../components/inputs/SignaturePad";
import { EnumChip, UserName } from "../crud/display";
import type { Values } from "../crud/types";
import { request } from "../dataProvider";
import { formatDateTime } from "../format";
import { useCan } from "../history";

/** The customer's and the technician's signatures (PUT /service-orders/{id}/signature). */
export const SignaturesCard = ({ order, refresh }: { order: Values; refresh: () => unknown }) => {
  const { t } = useTranslation();
  const canUpdate = useCan("service_orders.update");
  const { open: notify } = useNotification();
  const [kind, setKind] = useState<"customer" | "technician" | null>(null);
  const [signature, setSignature] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const save = async () => {
    if (!signature || !kind) return;
    setBusy(true);
    try {
      const blob = await (await fetch(signature)).blob();
      const body = new FormData();
      body.append("file", new File([blob], "signature.png", { type: "image/png" }));
      body.append("kind", kind);
      await request(`/service-orders/${order.id}/signature`, { method: "PUT", body });
      notify?.({ type: "success", message: t("serviceOrders.signatureSaved") });
      setKind(null);
      setSignature(null);
      await refresh();
    } catch (error) {
      notify?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const signatures = [
    { kind: "customer" as const, url: order.customerSignatureUrl as string | null },
    { kind: "technician" as const, url: order.technicianSignatureUrl as string | null },
  ];

  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Typography variant="h6" sx={{ mb: 2 }}>
          {t("serviceOrders.signatures")}
        </Typography>
        <Grid container spacing={2}>
          {signatures.map((each) => (
            <Grid item xs={12} md={6} key={each.kind}>
              <Typography variant="subtitle2" sx={{ mb: 1 }}>
                {t(`serviceOrders.${each.kind}Signature`)}
              </Typography>
              <Box sx={{ height: 120, border: 1, borderColor: "divider", borderRadius: 1, display: "flex", alignItems: "center", justifyContent: "center", bgcolor: "#fff" }}>
                {each.url ? (
                  <Box component="img" src={each.url} alt="" sx={{ maxHeight: 110, maxWidth: "100%" }} />
                ) : (
                  <Typography variant="body2" color="text.secondary">
                    {t("serviceOrders.noSignature")}
                  </Typography>
                )}
              </Box>
              {canUpdate && order.status !== "cancelled" && (
                <Button size="small" startIcon={<DrawOutlined />} sx={{ mt: 1 }} onClick={() => setKind(each.kind)}>
                  {each.url ? t("serviceOrders.signAgain") : t("serviceOrders.sign")}
                </Button>
              )}
            </Grid>
          ))}
        </Grid>
      </CardContent>
      <Dialog open={!!kind} onClose={() => setKind(null)} fullWidth maxWidth="sm">
        <DialogTitle>{kind && t(`serviceOrders.${kind}Signature`)}</DialogTitle>
        <DialogContent dividers>
          <SignaturePad label={t("serviceOrders.signHere")} onChange={setSignature} />
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setKind(null)} disabled={busy}>
            {t("buttons.cancel")}
          </Button>
          <Button variant="contained" disabled={busy || !signature} onClick={() => void save()}>
            {t("buttons.save")}
          </Button>
        </DialogActions>
      </Dialog>
    </Card>
  );
};

/** The changes of status of the order, oldest first. */
export const ServiceOrderHistory = ({ order }: { order: Values }) => {
  const { t } = useTranslation();
  const history = (order.history as Values[]) ?? [];
  if (history.length === 0) return null;
  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Typography variant="h6" sx={{ mb: 2 }}>
          {t("serviceOrders.statusHistory")}
        </Typography>
        <Box sx={{ overflowX: "auto" }}>
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>{t("fields.changedAt")}</TableCell>
                <TableCell>{t("fields.status")}</TableCell>
                <TableCell>{t("fields.createdBy")}</TableCell>
                <TableCell>{t("fields.notes")}</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {history.map((entry) => (
                <TableRow key={String(entry.id)}>
                  <TableCell>{formatDateTime(entry.changedAt)}</TableCell>
                  <TableCell>
                    <Stack direction="row" spacing={1} alignItems="center">
                      {entry.fromStatus ? <EnumChip enumName="serviceOrderStatus" value={entry.fromStatus} /> : null}
                      {entry.fromStatus ? <span>→</span> : null}
                      <EnumChip enumName="serviceOrderStatus" value={entry.toStatus} />
                    </Stack>
                  </TableCell>
                  <TableCell>
                    <UserName id={entry.createdBy} />
                  </TableCell>
                  <TableCell>{String(entry.notes ?? "")}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Box>
      </CardContent>
    </Card>
  );
};
