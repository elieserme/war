import { useMemo, useState } from "react";
import { useCustom, useNotification } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useForm } from "react-hook-form";
import { Link, useParams } from "react-router-dom";

import {
  Alert,
  Box,
  Button,
  Card,
  CardActionArea,
  CardContent,
  Chip,
  Grid,
  Stack,
  Typography,
} from "@mui/material";
import { DataGrid, type GridColDef } from "@mui/x-data-grid";
import { ArrowBack, DescriptionOutlined, PictureAsPdfOutlined, PlayArrowOutlined, TableChartOutlined } from "@mui/icons-material";

import { FormFields } from "../../crud/FormFields";
import type { FieldDef, Values } from "../../crud/types";
import { download, request } from "../../dataProvider";
import { useEnums } from "../../enums";
import {
  formatDate,
  formatDateTime,
  formatInteger,
  formatMoney,
  formatPercent,
  formatQuantity,
  today,
} from "../../format";

interface Param {
  name: string;
  label: string;
  type: "date" | "month" | "uuid" | "enum" | "boolean" | "decimal";
  required: boolean;
  defaultValue: string | null;
  values: string[] | null;
}

interface Column {
  key: string;
  label: string;
  type: "text" | "money" | "quantity" | "percent" | "integer" | "date" | "datetime";
  sum: boolean;
}

interface Entry {
  id: string;
  title: string;
  description: string;
  permission: string | null;
  orientation: string;
  params: Param[];
  columns: Column[];
  formats: string[];
}

interface Result {
  title: string;
  filters: string[];
  columns: Column[];
  rows: Values[];
  totals: Values;
  notes: string[];
}

// The group of each report in the catalog (04 §12.2)
const GROUPS: Record<string, string> = {
  "price-list": "stock",
  "stock-position": "stock",
  "stock-valuation": "stock",
  "stock-movements": "stock",
  "low-stock": "stock",
  "inventory-count-sheet": "stock",
  "abc-curve": "sales",
  sales: "sales",
  "sales-orders": "sales",
  commissions: "sales",
  "service-orders": "sales",
  "financial-titles": "financial",
  "cash-flow": "financial",
  dre: "financial",
  aging: "financial",
  "cash-session": "financial",
};

// The resource whose records a uuid parameter takes
const REFS: Record<string, { ref: string; label: (record: Values) => string }> = {
  storeId: { ref: "stores", label: (record) => String(record.name) },
  warehouseId: { ref: "warehouses", label: (record) => `${record.code} — ${record.name}` },
  categoryId: { ref: "product-categories", label: (record) => String(record.name) },
  productId: { ref: "products", label: (record) => `${record.sku} — ${record.name}` },
  brandId: { ref: "brands", label: (record) => String(record.name) },
  countId: { ref: "inventory-counts", label: (record) => String(record.code) },
  partnerId: { ref: "partners", label: (record) => String(record.name) },
  customerId: { ref: "partners", label: (record) => String(record.name) },
  supplierId: { ref: "partners", label: (record) => String(record.name) },
  accountId: { ref: "financial-accounts", label: (record) => String(record.name) },
  financialCategoryId: { ref: "financial-categories", label: (record) => String(record.name) },
  sessionId: { ref: "cash-sessions", label: (record) => formatDateTime(record.openedAt) },
  cashSessionId: { ref: "cash-sessions", label: (record) => formatDateTime(record.openedAt) },
};

const USER_PARAMS = ["sellerId", "userId", "technicianId", "operatorId"];

function useCatalog() {
  return useCustom<Entry[]>({ url: "/reports", method: "get", queryOptions: { staleTime: 5 * 60_000 } });
}

/** The reports the user can issue, by group (GET /reports). */
export const ReportsPage = () => {
  const { t } = useTranslation();
  const { data, isLoading } = useCatalog();
  const entries = data?.data ?? [];

  return (
    <Box>
      <Typography variant="h5" sx={{ mb: 1 }}>
        {t("reports.title")}
      </Typography>
      <Typography variant="body2" color="text.secondary" sx={{ mb: 3 }}>
        {t("reports.subtitle")}
      </Typography>
      {isLoading && <Typography color="text.secondary">{t("loading")}</Typography>}
      {!isLoading && entries.length === 0 && <Alert severity="info">{t("reports.none")}</Alert>}
      {["stock", "sales", "financial"].map((group) => {
        const reports = entries.filter((entry) => (GROUPS[entry.id] ?? "financial") === group);
        if (reports.length === 0) return null;
        return (
          <Box key={group} sx={{ mb: 4 }}>
            <Typography variant="h6" sx={{ mb: 1.5 }}>
              {t(`reports.groups.${group}`)}
            </Typography>
            <Grid container spacing={2}>
              {reports.map((entry) => (
                <Grid item xs={12} sm={6} lg={4} key={entry.id}>
                  <Card sx={{ height: "100%" }}>
                    <CardActionArea component={Link} to={`/reports/${entry.id}`} sx={{ height: "100%", p: 2.5, alignItems: "flex-start", display: "flex" }}>
                      <DescriptionOutlined color="primary" sx={{ mr: 1.5 }} />
                      <Box>
                        <Typography variant="subtitle1" fontWeight={600}>
                          {entry.title}
                        </Typography>
                        <Typography variant="body2" color="text.secondary">
                          {entry.description}
                        </Typography>
                      </Box>
                    </CardActionArea>
                  </Card>
                </Grid>
              ))}
            </Grid>
          </Box>
        );
      })}
    </Box>
  );
};

const formatCell = (type: Column["type"], value: unknown): string => {
  switch (type) {
    case "money":
      return formatMoney(value);
    case "quantity":
      return formatQuantity(value);
    case "percent":
      return formatPercent(value);
    case "integer":
      return formatInteger(value);
    case "date":
      return formatDate(value);
    case "datetime":
      return formatDateTime(value);
    default:
      return value === null || value === undefined ? "" : String(value);
  }
};

// The month input gives "2026-10"; the dates of the report go as they are
const query = (values: Values): string =>
  new URLSearchParams(
    Object.entries(values)
      .filter(([, value]) => value !== null && value !== undefined && value !== "")
      .map(([key, value]) => [key, String(value)]),
  ).toString();

/** One report: its parameters, the result on the screen and the PDF and CSV files (GET /reports/{id}). */
// A period without a default of the API: this month up to today
const periodDefault = (name: string, type: string): string | null => {
  const day = today();
  if (type === "month") return day.slice(0, 7);
  if (type !== "date") return null;
  if (/from|start/i.test(name)) return `${day.slice(0, 8)}01`;
  if (/to|end/i.test(name)) return day;
  return null;
};

export const ReportPage = () => {
  const { t } = useTranslation();
  const { id } = useParams();
  const { open } = useNotification();
  const { data } = useCatalog();
  const entry = data?.data?.find((each) => each.id === id);
  const [result, setResult] = useState<Result | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const enums = useEnums();
  // A value of a choice: the panel's label, the label of an enum of the API with that value, or the value
  const valueLabel = (param: string, value: string): string => {
    const own = t(`reports.values.${param}.${value}`, { defaultValue: "" }) || t(`reports.values.${value}`, { defaultValue: "" });
    if (own) return own;
    const preferred = param === "reason" ? "stockMovementReason" : param === "kind" ? "financialTitleKind" : null;
    const lists = preferred ? [enums[preferred] ?? [], ...Object.values(enums)] : Object.values(enums);
    return lists.flat().find((option) => option.value === value)?.label ?? value;
  };

  const fields = useMemo<FieldDef[]>(
    () =>
      (entry?.params ?? []).map((param): FieldDef => {
        const base = { name: param.name, label: param.label, required: param.required, width: 4 };
        switch (param.type) {
          case "date":
            return { ...base, type: "date" };
          case "month":
            return { ...base, type: "text", help: "reports.monthHelp" };
          case "boolean":
            return { ...base, type: "boolean" };
          case "decimal":
            return { ...base, type: "decimal" };
          case "enum":
            // The values of the report, with the labels of the panel when it has them
            return {
              ...base,
              type: "enum",
              options: (param.values ?? []).map((value) => ({ value, label: valueLabel(param.name, value) })),
            };
          default:
            if (USER_PARAMS.includes(param.name)) return { ...base, type: "user" };
            return { ...base, type: "ref", ref: REFS[param.name]?.ref ?? "", refLabel: REFS[param.name]?.label };
        }
      }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [entry, enums],
  );

  const defaults = useMemo(
    () =>
      Object.fromEntries(
        (entry?.params ?? []).map((param) => [
          param.name,
          param.type === "boolean" ? param.defaultValue === "true" : (param.defaultValue ?? periodDefault(param.name, param.type)),
        ]),
      ),
    [entry],
  );

  const { control, handleSubmit, formState, getValues } = useForm<Values>({ values: defaults });

  if (!entry) {
    return <Typography color="text.secondary">{t("loading")}</Typography>;
  }

  const run = async (values: Values) => {
    setBusy("json");
    try {
      setResult(await request<Result>(`/reports/${entry.id}?format=json&${query(values)}`));
    } catch (error) {
      setResult(null);
      open?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(null);
    }
  };

  const save = async (format: "pdf" | "csv") => {
    setBusy(format);
    try {
      await download(`/reports/${entry.id}?format=${format}&${query(getValues())}`, format === "pdf" ? "application/pdf" : "text/csv");
    } catch (error) {
      open?.({ type: "error", message: (error as Error).message });
    } finally {
      setBusy(null);
    }
  };

  const columns: GridColDef<Values>[] = (result?.columns ?? []).map((column) => {
    const numeric = ["money", "quantity", "percent", "integer"].includes(column.type);
    return {
      field: column.key,
      headerName: column.label,
      flex: column.type === "text" ? 2 : 1,
      minWidth: column.type === "text" ? 180 : 120,
      align: numeric ? "right" : "left",
      headerAlign: numeric ? "right" : "left",
      sortable: false,
      valueFormatter: (value: unknown) => formatCell(column.type, value),
    };
  });
  const grouped = result?.rows.some((row) => row.group !== undefined);
  const gridColumns: GridColDef<Values>[] = grouped
    ? [{ field: "group", headerName: t("reports.group"), flex: 1, minWidth: 160, sortable: false }, ...columns]
    : columns;
  const sums = (result?.columns ?? []).filter((column) => column.sum);

  return (
    <Box>
      <Button component={Link} to="/reports" startIcon={<ArrowBack />} sx={{ mb: 1 }}>
        {t("reports.title")}
      </Button>
      <Card>
        <CardContent sx={{ p: 3 }}>
          <Typography variant="h5">{entry.title}</Typography>
          <Typography variant="body2" color="text.secondary" sx={{ mb: 3 }}>
            {entry.description}
          </Typography>
          {fields.length > 0 && (
            <ReportParams fields={fields} control={control} errors={formState.errors} />
          )}
          <Stack direction="row" spacing={1} sx={{ mt: 3 }} flexWrap="wrap" useFlexGap>
            <Button variant="contained" startIcon={<PlayArrowOutlined />} disabled={!!busy} onClick={() => void handleSubmit(run)()}>
              {t("reports.run")}
            </Button>
            {entry.formats.includes("pdf") && (
              <Button variant="outlined" startIcon={<PictureAsPdfOutlined />} disabled={!!busy} onClick={() => void handleSubmit(() => save("pdf"))()}>
                {t("reports.pdf")}
              </Button>
            )}
            {entry.formats.includes("csv") && (
              <Button variant="outlined" startIcon={<TableChartOutlined />} disabled={!!busy} onClick={() => void handleSubmit(() => save("csv"))()}>
                {t("reports.csv")}
              </Button>
            )}
          </Stack>
        </CardContent>
      </Card>

      {result && (
        <Card sx={{ mt: 2 }}>
          <CardContent sx={{ p: 3 }}>
            <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap sx={{ mb: 2 }}>
              {result.filters.map((filter) => (
                <Chip key={filter} size="small" label={filter} />
              ))}
            </Stack>
            <DataGrid
              rows={result.rows.map((row, index) => ({ ...row, __id: index }))}
              getRowId={(row) => row.__id as number}
              columns={gridColumns}
              autoHeight
              density="compact"
              disableRowSelectionOnClick
              disableColumnMenu
              initialState={{ pagination: { paginationModel: { pageSize: 50 } } }}
              pageSizeOptions={[25, 50, 100]}
              sx={{ border: 0 }}
            />
            <Stack direction="row" spacing={3} flexWrap="wrap" useFlexGap sx={{ mt: 2 }}>
              <Typography variant="body2">
                <strong>{t("reports.rows")}:</strong> {formatInteger(result.totals.count)}
              </Typography>
              {sums.map((column) => (
                <Typography variant="body2" key={column.key}>
                  <strong>{column.label}:</strong> {formatCell(column.type, result.totals[column.key])}
                </Typography>
              ))}
            </Stack>
            {result.notes.length > 0 && (
              <Box sx={{ mt: 2 }}>
                {result.notes.map((note) => (
                  <Typography key={note} variant="body2" color="text.secondary">
                    {note}
                  </Typography>
                ))}
              </Box>
            )}
          </CardContent>
        </Card>
      )}
    </Box>
  );
};

type ReportParamsProps = {
  fields: FieldDef[];
  control: ReturnType<typeof useForm<Values>>["control"];
  errors: unknown;
};

const ReportParams = ({ fields, control, errors }: ReportParamsProps) => (
  <FormFields fields={fields} control={control as never} errors={errors} scope="reports.params" />
);
