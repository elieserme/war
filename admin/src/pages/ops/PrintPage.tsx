import { useCustom } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useNavigate, useParams } from "react-router-dom";

import { Box, Button, Divider, Grid, Stack, Table, TableBody, TableCell, TableHead, TableRow, Typography } from "@mui/material";
import { ArrowBack, PrintOutlined } from "@mui/icons-material";

import type { Values } from "../../crud/types";
import { useEnumLabel } from "../../enums";
import { formatDate, formatDateTime, formatMoney, formatQuantity } from "../../format";

interface Party {
  name: string | null;
  document: string | null;
  email: string | null;
  phone: string | null;
  address: string | null;
}

interface PrintDocument {
  company: Party;
  store: Party | null;
  customer: Party | null;
  order: Values;
  payments?: { method: string; amount: string; installments: number; receivedAmount: string | null }[];
  totalInWords: string;
}

const PartyBlock = ({ title, party }: { title?: string; party: Party | null }) =>
  party ? (
    <Box>
      {title && (
        <Typography variant="overline" color="text.secondary">
          {title}
        </Typography>
      )}
      <Typography variant="subtitle1" fontWeight={700}>
        {party.name}
      </Typography>
      {[party.document, party.address, [party.phone, party.email].filter(Boolean).join(" · ")].filter(Boolean).map((line) => (
        <Typography key={line} variant="body2">
          {line}
        </Typography>
      ))}
    </Box>
  ) : null;

/**
 * Printable sale or service order (GET /{resource}/{id}/print, 04 §8 e §9): the
 * browser prints it, or saves it as PDF.
 */
export const PrintPage = ({ resource }: { resource: "sales-orders" | "service-orders" }) => {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const navigate = useNavigate();
  const { id } = useParams();
  const { data, isLoading } = useCustom<PrintDocument>({ url: `/${resource}/${id}/print`, method: "get" });
  const document = data?.data;
  const order = document?.order;
  const service = resource === "service-orders";
  const items = (order?.items as Values[]) ?? [];
  const equipments = (order?.equipments as Values[]) ?? [];

  return (
    // Paper: always the light scheme, also when the admin is dark
    <Box className="light" sx={{ bgcolor: "#fff", colorScheme: "light", minHeight: "100vh", p: { xs: 2, md: 4 }, "@media print": { p: 0 } }}>
      <Stack direction="row" spacing={1} sx={{ mb: 3, "@media print": { display: "none" } }}>
        <Button startIcon={<ArrowBack />} onClick={() => navigate(-1)}>
          {t("documents.back")}
        </Button>
        <Button variant="contained" startIcon={<PrintOutlined />} onClick={() => window.print()} disabled={!document}>
          {t("documents.print")}
        </Button>
      </Stack>
      {isLoading && <Typography>{t("loading")}</Typography>}
      {document && order && (
        <Box sx={{ maxWidth: 800, mx: "auto", color: "#111827" }}>
          <Stack direction="row" justifyContent="space-between" alignItems="flex-start" spacing={2}>
            <PartyBlock party={document.company} />
            <Box sx={{ textAlign: "right" }}>
              <Typography variant="h5" fontWeight={700}>
                {service ? t("documents.serviceOrder") : order.status === "quote" ? t("documents.quote") : t("documents.salesOrder")}
              </Typography>
              <Typography variant="h6">{String(order.code)}</Typography>
              <Typography variant="body2">
                {service ? formatDateTime(order.openedAt) : formatDate(order.issueDate)}
              </Typography>
              {!service && !!order.validUntil && (
                <Typography variant="body2">{t("documents.validUntil", { date: formatDate(order.validUntil) })}</Typography>
              )}
            </Box>
          </Stack>
          <Divider sx={{ my: 2 }} />
          <Grid container spacing={2}>
            <Grid item xs={6}>
              <PartyBlock title={t("documents.customer")} party={document.customer} />
            </Grid>
            <Grid item xs={6}>
              <PartyBlock title={t("documents.store")} party={document.store} />
            </Grid>
          </Grid>

          {service && (
            <Box sx={{ mt: 3 }}>
              <Typography variant="subtitle2">{t("fields.reportedIssue")}</Typography>
              <Typography variant="body2" sx={{ whiteSpace: "pre-wrap" }}>{String(order.reportedIssue ?? "")}</Typography>
              {equipments.length > 0 && (
                <Table size="small" sx={{ mt: 2 }}>
                  <TableHead>
                    <TableRow>
                      <TableCell>{t("fields.equipmentType")}</TableCell>
                      <TableCell>{t("fields.brand")} / {t("fields.model")}</TableCell>
                      <TableCell>{t("fields.serialNumber")}</TableCell>
                      <TableCell>{t("fields.accessories")}</TableCell>
                      <TableCell>{t("fields.condition")}</TableCell>
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {equipments.map((equipment, index) => (
                      <TableRow key={index}>
                        <TableCell>{String(equipment.equipmentType ?? "")}</TableCell>
                        <TableCell>{[equipment.brand, equipment.model].filter(Boolean).join(" ")}</TableCell>
                        <TableCell>{String(equipment.serialNumber ?? equipment.imei ?? "")}</TableCell>
                        <TableCell>{String(equipment.accessories ?? "")}</TableCell>
                        <TableCell>{String(equipment.condition ?? "")}</TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              )}
              {!!order.diagnosis && (
                <>
                  <Typography variant="subtitle2" sx={{ mt: 2 }}>{t("fields.diagnosis")}</Typography>
                  <Typography variant="body2" sx={{ whiteSpace: "pre-wrap" }}>{String(order.diagnosis)}</Typography>
                </>
              )}
              {!!order.solution && (
                <>
                  <Typography variant="subtitle2" sx={{ mt: 2 }}>{t("fields.solution")}</Typography>
                  <Typography variant="body2" sx={{ whiteSpace: "pre-wrap" }}>{String(order.solution)}</Typography>
                </>
              )}
            </Box>
          )}

          <Table size="small" sx={{ mt: 3 }}>
            <TableHead>
              <TableRow>
                <TableCell>{t("fields.description")}</TableCell>
                <TableCell align="right">{t("fields.quantity")}</TableCell>
                <TableCell align="right">{t("fields.unitPrice")}</TableCell>
                <TableCell align="right">{t("fields.discountAmount")}</TableCell>
                <TableCell align="right">{t("fields.total")}</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {items.map((item, index) => (
                <TableRow key={index}>
                  <TableCell>{String(item.description ?? "")}</TableCell>
                  <TableCell align="right">{`${formatQuantity(item.quantity)} ${item.unitCode ?? ""}`}</TableCell>
                  <TableCell align="right">{formatMoney(item.unitPrice)}</TableCell>
                  <TableCell align="right">{formatMoney(Number(item.discountAmount ?? 0) + Number(item.apportionedDiscount ?? 0))}</TableCell>
                  <TableCell align="right">{formatMoney(item.total)}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>

          <Stack alignItems="flex-end" spacing={0.5} sx={{ mt: 2 }}>
            {service ? (
              <>
                <Typography variant="body2">{t("fields.subtotalProducts")}: {formatMoney(order.subtotalProducts)}</Typography>
                <Typography variant="body2">{t("fields.subtotalServices")}: {formatMoney(order.subtotalServices)}</Typography>
              </>
            ) : (
              <Typography variant="body2">{t("fields.subtotal")}: {formatMoney(order.subtotal)}</Typography>
            )}
            {Number(order.discountAmount) > 0 && <Typography variant="body2">{t("fields.discountAmount")}: − {formatMoney(order.discountAmount)}</Typography>}
            {Number(order.freightAmount ?? 0) > 0 && <Typography variant="body2">{t("fields.freightAmount")}: {formatMoney(order.freightAmount)}</Typography>}
            {Number(order.otherAmount ?? 0) > 0 && <Typography variant="body2">{t("fields.otherAmount")}: {formatMoney(order.otherAmount)}</Typography>}
            <Typography variant="h6">{t("fields.total")}: {formatMoney(order.total)}</Typography>
            <Typography variant="caption" color="text.secondary">({document.totalInWords})</Typography>
          </Stack>

          {(document.payments?.length ?? 0) > 0 && (
            <Box sx={{ mt: 2 }}>
              <Typography variant="subtitle2">{t("fields.payments")}</Typography>
              {document.payments!.map((payment, index) => (
                <Typography key={index} variant="body2">
                  {payment.method}: {formatMoney(payment.amount)}
                  {payment.installments > 1 ? ` (${payment.installments}x)` : ""}
                  {payment.receivedAmount ? ` — ${t("fields.receivedAmount")} ${formatMoney(payment.receivedAmount)}` : ""}
                </Typography>
              ))}
            </Box>
          )}

          {service && (
            <Box sx={{ mt: 2 }}>
              <Typography variant="body2">
                {t("documents.status")}: {label("serviceOrderStatus", order.status)}
                {order.warrantyUntil ? ` · ${t("documents.warrantyUntil", { date: formatDate(order.warrantyUntil) })}` : ` · ${t("documents.warrantyDays", { days: order.warrantyDays })}`}
              </Typography>
              {!!order.customerNotes && <Typography variant="body2" sx={{ mt: 1, whiteSpace: "pre-wrap" }}>{String(order.customerNotes)}</Typography>}
            </Box>
          )}
          {!service && !!order.notes && <Typography variant="body2" sx={{ mt: 2, whiteSpace: "pre-wrap" }}>{String(order.notes)}</Typography>}

          <Grid container spacing={4} sx={{ mt: 6 }}>
            {[
              { key: "customer", url: order.customerSignatureUrl as string | undefined },
              ...(service ? [{ key: "technician", url: order.technicianSignatureUrl as string | undefined }] : []),
            ].map((signature) => (
              <Grid item xs={6} key={signature.key}>
                <Box sx={{ height: 70, display: "flex", alignItems: "flex-end", justifyContent: "center" }}>
                  {signature.url && <Box component="img" src={signature.url} alt="" sx={{ maxHeight: 70 }} />}
                </Box>
                <Divider />
                <Typography variant="caption" sx={{ display: "block", textAlign: "center" }}>
                  {t(`documents.${signature.key}Signature`)}
                </Typography>
              </Grid>
            ))}
          </Grid>
        </Box>
      )}
    </Box>
  );
};
