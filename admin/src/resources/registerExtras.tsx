import { useState } from "react";
import { useCustom, useInvalidate, useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";
import { Link } from "react-router-dom";

import {
  Button,
  Card,
  CardContent,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  Grid,
  Skeleton,
  Stack,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  Typography,
} from "@mui/material";
import {
  PriceChangeOutlined,
  TravelExploreOutlined,
} from "@mui/icons-material";

import { GalleryUpload, ImageUpload } from "../components/ImageUpload";
import { Detail } from "../crud/CrudShow";
import { FormFields } from "../crud/FormFields";
import type { FormTools, Values } from "../crud/types";
import { request } from "../dataProvider";
import {
  formatDateTime,
  formatInteger,
  formatMoney,
  formatQuantity,
} from "../format";
import { useCan } from "../history";
import { normalizeCnpj } from "../shared/documents";

interface CompanyData {
  legalName: string;
  tradeName: string | null;
  email: string | null;
  phone: string | null;
  address: {
    zipCode: string | null;
    street: string | null;
    number: string | null;
    complement: string | null;
    district: string | null;
    city: string | null;
    cityIbgeCode: string | null;
    state: string | null;
  } | null;
}

/** Fills a company partner from the CNPJ (GET /utils/cnpj, 05 §7). */
export const CnpjLookup = ({ form }: { form: FormTools }) => {
  const { t } = useTranslation();
  const { open } = useNotification();
  const [busy, setBusy] = useState(false);

  const lookup = async () => {
    const cnpj = normalizeCnpj(String(form.getValues().document ?? ""));
    if (cnpj.length !== 14) {
      open?.({ type: "error", message: t("partners.lookupNeedsCnpj") });
      return;
    }
    setBusy(true);
    try {
      const data = await request<CompanyData>(`/utils/cnpj/${cnpj}`);
      form.setValue("personType", "company");
      form.setValue("name", data.legalName);
      form.setValue("tradeName", data.tradeName);
      if (data.email) form.setValue("email", data.email.toLowerCase());
      if (data.phone) form.setValue("phone", data.phone.replace(/\D/g, ""));
      const addresses =
        (form.getValues().addresses as Values[] | undefined) ?? [];
      if (data.address?.street && addresses.length === 0) {
        form.setValue("addresses", [
          { kind: "main", country: "BR", isDefault: true, ...data.address },
        ]);
      }
      open?.({ type: "success", message: t("partners.lookupDone") });
    } catch (error) {
      open?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  return (
    <Stack direction="row" justifyContent="flex-end" sx={{ mb: 2 }}>
      <Button
        variant="outlined"
        startIcon={<TravelExploreOutlined />}
        disabled={busy}
        onClick={() => void lookup()}
      >
        {t("partners.lookup")}
      </Button>
    </Stack>
  );
};

interface PartnerFigures {
  totalSold: string;
  salesCount: number;
  lastSaleAt: string | null;
  totalPurchased: string;
  receiptsCount: number;
  openReceivable: string;
  overdueReceivable: string;
  openPayable: string;
  openServiceOrders: number;
}

/** Sold, bought and owed by the partner (GET /partners/{id}/summary). */
export const PartnerSummary = ({ id }: { id: string }) => {
  const { t } = useTranslation();
  const { data, isLoading } = useCustom<PartnerFigures>({
    url: `/partners/${id}/summary`,
    method: "get",
    errorNotification: false,
  });
  const summary = data?.data;
  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Typography variant="h6" sx={{ mb: 2 }}>
          {t("partners.summary.title")}
        </Typography>
        {isLoading && <Skeleton variant="rounded" height={60} />}
        {summary && (
          <Grid container spacing={2}>
            {[
              ["totalSold", formatMoney(summary.totalSold)],
              ["salesCount", formatInteger(summary.salesCount)],
              ["lastSaleAt", formatDateTime(summary.lastSaleAt)],
              ["totalPurchased", formatMoney(summary.totalPurchased)],
              ["openReceivable", formatMoney(summary.openReceivable)],
              ["overdueReceivable", formatMoney(summary.overdueReceivable)],
              ["openPayable", formatMoney(summary.openPayable)],
              ["openServiceOrders", formatInteger(summary.openServiceOrders)],
            ].map(([key, value]) => (
              <Grid item key={key} xs={6} md={3}>
                <Detail label={t(`partners.summary.${key}`)}>{value}</Detail>
              </Grid>
            ))}
          </Grid>
        )}
      </CardContent>
    </Card>
  );
};

interface StockRow {
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  quantity: string;
  reserved: string;
  available: string;
  averageCost: string | null;
}

/** The main image and the gallery of a product (tab "Imagens": the gallery loads when it opens). */
export const ProductImages = ({
  record,
  refresh,
}: {
  record: Values;
  refresh: () => unknown;
}) => {
  const canUpdate = useCan("products.update");
  const id = String(record.id);
  const gallery = useCustom<
    { id: string; url: string; thumbUrl: string | null }[]
  >({ url: `/products/${id}/images`, method: "get", errorNotification: false });
  return (
    <>
      <ImageUpload
        path={`/products/${id}/image`}
        imageUrl={record.imageUrl as string | null}
        disabled={!canUpdate}
        onChanged={refresh}
      />
      <GalleryUpload
        path={`/products/${id}/images`}
        images={gallery.data?.data ?? []}
        disabled={!canUpdate}
        onChanged={() => gallery.refetch()}
      />
    </>
  );
};

/** The stock of a product by warehouse (tab "Estoque": loads when it opens). */
export const ProductStock = ({ record }: { record: Values }) => {
  const { t } = useTranslation();
  const id = String(record.id);
  const stock = useCustom<StockRow[]>({
    url: `/products/${id}/stock`,
    method: "get",
    errorNotification: false,
  });

  return (
    <Card sx={{ mt: 2 }}>
      <CardContent sx={{ p: 3 }}>
        <Stack
          direction="row"
          justifyContent="space-between"
          alignItems="center"
          sx={{ mb: 2 }}
        >
          <Typography variant="h6">{t("products.stockTitle")}</Typography>
          <Button component={Link} to={`/stock/movements?productId=${id}`}>
            {t("products.movements")}
          </Button>
        </Stack>
        <Table size="small">
          <TableHead>
            <TableRow>
              <TableCell>{t("fields.warehouseId")}</TableCell>
              <TableCell align="right">{t("fields.quantity")}</TableCell>
              <TableCell align="right">{t("fields.reserved")}</TableCell>
              <TableCell align="right">{t("fields.available")}</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {(stock.data?.data ?? []).map((row) => (
              <TableRow key={row.warehouseId}>
                <TableCell>{`${row.warehouseCode} — ${row.warehouseName}`}</TableCell>
                <TableCell align="right">
                  {formatQuantity(row.quantity)}
                </TableCell>
                <TableCell align="right">
                  {formatQuantity(row.reserved)}
                </TableCell>
                <TableCell align="right">
                  {formatQuantity(row.available)}
                </TableCell>
              </TableRow>
            ))}
            {stock.data?.data?.length === 0 && (
              <TableRow>
                <TableCell colSpan={4}>{t("products.noStock")}</TableCell>
              </TableRow>
            )}
          </TableBody>
        </Table>
        {stock.isLoading && (
          <Skeleton variant="rounded" height={60} sx={{ mt: 1 }} />
        )}
      </CardContent>
    </Card>
  );
};

/** Price change of every product of a category (POST /products/bulk-price). */
export const BulkPriceButton = () => {
  const { t } = useTranslation();
  const canUpdate = useCan("products.update");
  const invalidate = useInvalidate();
  const { open: notify } = useNotification();
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const { control, handleSubmit, formState, reset } = useForm<Values>({
    defaultValues: { mode: "percent", value: null, categoryId: null },
  });

  if (!canUpdate) return null;

  const submit = async (values: Values) => {
    setBusy(true);
    try {
      const result = await request<{ updated: number }>(
        "/products/bulk-price",
        { method: "POST", body: JSON.stringify(values) },
      );
      notify?.({
        type: "success",
        message: t("products.bulkPrice.done", { count: result.updated }),
      });
      await invalidate({ resource: "products", invalidates: ["list"] });
      setOpen(false);
      reset();
    } catch (error) {
      notify?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <Button
        variant="outlined"
        startIcon={<PriceChangeOutlined />}
        onClick={() => setOpen(true)}
      >
        {t("products.bulkPrice.title")}
      </Button>
      <Dialog
        open={open}
        onClose={() => setOpen(false)}
        fullWidth
        maxWidth="sm"
      >
        <DialogTitle>{t("products.bulkPrice.title")}</DialogTitle>
        <DialogContent dividers>
          <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
            {t("products.bulkPrice.help")}
          </Typography>
          <FormFields
            control={control as never}
            errors={formState.errors}
            scope="products.bulkPrice"
            fields={[
              {
                name: "categoryId",
                type: "ref",
                ref: "product-categories",
                required: true,
                width: 12,
                refLabel: (record) => String(record.name),
              },
              {
                name: "mode",
                type: "enum",
                enumName: "bulkPriceMode",
                required: true,
                width: 6,
              },
              { name: "value", type: "decimal", required: true, width: 6 },
            ]}
          />
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setOpen(false)} disabled={busy}>
            {t("buttons.cancel")}
          </Button>
          <Button
            variant="contained"
            disabled={busy}
            onClick={() => void handleSubmit(submit)()}
          >
            {t("products.bulkPrice.apply")}
          </Button>
        </DialogActions>
      </Dialog>
    </>
  );
};
