import { useState } from "react";
import { useCustom } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { Link, useNavigate } from "react-router-dom";
import type { ReactNode } from "react";

import {
  Alert,
  Box,
  Card,
  CardActionArea,
  CardContent,
  Chip,
  MenuItem,
  Skeleton,
  Stack,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  TextField,
  Tooltip,
  Typography,
} from "@mui/material";

import { RefSelect } from "../components/inputs/RefSelect";
import { useEnumLabel } from "../enums";
import { formatDate, formatInteger, formatMoney, formatPercent, formatQuantity } from "../format";
import { useCan } from "../history";

interface Figures {
  count: number;
  total: string;
  averageTicket: string;
}

interface Summary {
  dateFrom: string;
  dateTo: string;
  sales: { current: Figures; previous: Figures; totalChangePercent: string | null };
  serviceOrders: { status: string; count: number }[] | null;
  receivable: { today: string; overdue: string } | null;
  payable: { today: string; overdue: string } | null;
  accounts: { id: string; name: string; kind: string; balance: string }[] | null;
  lowStock: number;
  topProducts: { productId: string; sku: string; name: string; quantity: string; total: string }[];
}

interface Point {
  date: string;
  count: number;
  total: string;
}

const PERIODS = ["today", "7d", "30d", "month"] as const;

const Tile = ({ label, value, hint, to, loading }: { label: string; value: ReactNode; hint?: ReactNode; to?: string; loading: boolean }) => {
  const content = (
    <CardContent sx={{ p: 2.5 }}>
      <Typography variant="caption" color="text.secondary">
        {label}
      </Typography>
      {loading ? <Skeleton width={120} height={36} /> : <Typography variant="h5">{value}</Typography>}
      {hint && (
        <Typography variant="caption" color="text.secondary" component="div">
          {hint}
        </Typography>
      )}
    </CardContent>
  );
  return <Card sx={{ height: "100%" }}>{to ? <CardActionArea component={Link} to={to} sx={{ height: "100%" }}>{content}</CardActionArea> : content}</Card>;
};

/** One series of totals by day, week or month (GET /dashboard/sales-chart). */
const SalesChart = ({ points, groupBy }: { points: Point[]; groupBy: string }) => {
  const { t } = useTranslation();
  const max = Math.max(...points.map((point) => Number(point.total)), 0);
  if (points.length === 0) return null;
  return (
    <Box>
      <Box sx={{ display: "flex", alignItems: "flex-end", gap: "2px", height: 180, borderBottom: 1, borderColor: "divider" }}>
        {points.map((point) => {
          const height = max > 0 ? (Number(point.total) / max) * 100 : 0;
          return (
            <Tooltip
              key={point.date}
              title={`${groupBy === "month" ? point.date.slice(0, 7).split("-").reverse().join("/") : formatDate(point.date)} · ${formatMoney(point.total)} · ${t("dashboard.salesCount", { count: point.count })}`}
            >
              {/* The hover target is the whole column, taller than the bar */}
              <Box sx={{ flex: 1, height: "100%", display: "flex", alignItems: "flex-end", cursor: "default", "&:hover > div": { bgcolor: "primary.dark" } }}>
                <Box sx={{ width: "100%", height: `${height}%`, minHeight: Number(point.total) > 0 ? 2 : 0, bgcolor: "primary.main", borderRadius: "4px 4px 0 0" }} />
              </Box>
            </Tooltip>
          );
        })}
      </Box>
      <Stack direction="row" justifyContent="space-between" sx={{ mt: 0.5 }}>
        <Typography variant="caption" color="text.secondary">
          {formatDate(points[0].date)}
        </Typography>
        <Typography variant="caption" color="text.secondary">
          {t("dashboard.max", { value: formatMoney(max) })}
        </Typography>
        <Typography variant="caption" color="text.secondary">
          {formatDate(points[points.length - 1].date)}
        </Typography>
      </Stack>
    </Box>
  );
};

/** The day of the company: sales, money due, service orders and stock (04 §12.1). */
export const DashboardPage = () => {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const navigate = useNavigate();
  const canRead = useCan("dashboard.read");
  const [period, setPeriod] = useState<(typeof PERIODS)[number]>("30d");
  const [storeId, setStoreId] = useState<string | null>(null);
  // Every period of the panel fits in days (up to a month)
  const groupBy = "day";

  const summary = useCustom<Summary>({
    url: "/dashboard/summary",
    method: "get",
    config: { query: { period, storeId: storeId ?? undefined } },
    queryOptions: { enabled: canRead },
  });
  const chart = useCustom<Point[]>({
    url: "/dashboard/sales-chart",
    method: "get",
    config: { query: { period: period === "today" ? "7d" : period, groupBy, storeId: storeId ?? undefined } },
    queryOptions: { enabled: canRead },
  });

  if (!canRead) {
    return <Alert severity="info">{t("dashboard.forbidden")}</Alert>;
  }

  const data = summary.data?.data;
  const loading = summary.isLoading;
  const change = data?.sales.totalChangePercent;

  return (
    <Box>
      <Stack direction={{ xs: "column", md: "row" }} justifyContent="space-between" spacing={2} sx={{ mb: 3 }}>
        <Box>
          <Typography variant="h5">{t("dashboard.title")}</Typography>
          <Typography variant="body2" color="text.secondary">
            {data ? t("dashboard.period", { from: formatDate(data.dateFrom), to: formatDate(data.dateTo) }) : t("dashboard.subtitle")}
          </Typography>
        </Box>
        <Stack direction="row" spacing={1}>
          <TextField select label={t("dashboard.periodLabel")} value={period} onChange={(event) => setPeriod(event.target.value as typeof period)} sx={{ minWidth: 160 }}>
            {PERIODS.map((each) => (
              <MenuItem key={each} value={each}>
                {t(`dashboard.periods.${each}`)}
              </MenuItem>
            ))}
          </TextField>
          <Box sx={{ minWidth: 220 }}>
            <RefSelect resource="stores" label={t("fields.storeId")} value={storeId} optionLabel={(record) => String(record.name)} onChange={(id) => setStoreId(id)} />
          </Box>
        </Stack>
      </Stack>

      <Box sx={{ display: "grid", gap: 2, gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))", mb: 2 }}>
        <Tile
          label={t("dashboard.sales")}
          loading={loading}
          value={formatMoney(data?.sales.current.total)}
          to="/sales-orders"
          hint={
            data && (
              <>
                {t("dashboard.salesCount", { count: data.sales.current.count })}
                {change !== null && change !== undefined && (
                  <Box component="span" sx={{ color: Number(change) >= 0 ? "success.main" : "error.main", ml: 1 }}>
                    {Number(change) >= 0 ? "▲" : "▼"} {formatPercent(Math.abs(Number(change)))} {t("dashboard.vsPrevious")}
                  </Box>
                )}
              </>
            )
          }
        />
        <Tile label={t("dashboard.averageTicket")} loading={loading} value={formatMoney(data?.sales.current.averageTicket)}
          hint={data && t("dashboard.previousTicket", { value: formatMoney(data.sales.previous.averageTicket) })} />
        {data?.receivable !== null && (
          <Tile label={t("dashboard.receivableToday")} loading={loading} value={formatMoney(data?.receivable?.today)} to="/financial-installments?kind=receivable"
            hint={data?.receivable && <Box component="span" sx={{ color: Number(data.receivable.overdue) > 0 ? "error.main" : undefined }}>{t("dashboard.overdue", { value: formatMoney(data.receivable.overdue) })}</Box>} />
        )}
        {data?.payable !== null && (
          <Tile label={t("dashboard.payableToday")} loading={loading} value={formatMoney(data?.payable?.today)} to="/financial-installments?kind=payable"
            hint={data?.payable && <Box component="span" sx={{ color: Number(data.payable.overdue) > 0 ? "error.main" : undefined }}>{t("dashboard.overdue", { value: formatMoney(data.payable.overdue) })}</Box>} />
        )}
        <Tile label={t("dashboard.lowStock")} loading={loading} value={formatInteger(data?.lowStock)} to="/stock/balances?belowMin=true" hint={t("dashboard.lowStockHint")} />
      </Box>

      <Box sx={{ display: "grid", gap: 2, gridTemplateColumns: { xs: "1fr", lg: "2fr 1fr" } }}>
        <Card>
          <CardContent sx={{ p: 3 }}>
            <Typography variant="h6" sx={{ mb: 2 }}>
              {t("dashboard.salesChart")}
            </Typography>
            {chart.isLoading ? <Skeleton variant="rounded" height={180} /> : <SalesChart points={chart.data?.data ?? []} groupBy={groupBy} />}
          </CardContent>
        </Card>

        {data?.serviceOrders && (
          <Card>
            <CardContent sx={{ p: 3 }}>
              <Typography variant="h6" sx={{ mb: 2 }}>
                {t("dashboard.serviceOrders")}
              </Typography>
              <Stack spacing={1}>
                {data.serviceOrders.map((each) => (
                  <Stack key={each.status} direction="row" justifyContent="space-between" alignItems="center"
                    component={Link} to={`/service-orders?status=${each.status}`} sx={{ color: "inherit", textDecoration: "none" }}>
                    <Typography variant="body2">{label("serviceOrderStatus", each.status)}</Typography>
                    <Chip size="small" label={each.count} color={each.count > 0 ? "primary" : "default"} variant="outlined" />
                  </Stack>
                ))}
              </Stack>
            </CardContent>
          </Card>
        )}

        <Card>
          <CardContent sx={{ p: 3 }}>
            <Typography variant="h6" sx={{ mb: 2 }}>
              {t("dashboard.topProducts")}
            </Typography>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>{t("fields.productId")}</TableCell>
                  <TableCell align="right">{t("fields.quantity")}</TableCell>
                  <TableCell align="right">{t("fields.total")}</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {(data?.topProducts ?? []).map((product) => (
                  <TableRow key={product.productId}>
                    <TableCell>{`${product.sku} — ${product.name}`}</TableCell>
                    <TableCell align="right">{formatQuantity(product.quantity)}</TableCell>
                    <TableCell align="right">{formatMoney(product.total)}</TableCell>
                  </TableRow>
                ))}
                {data && data.topProducts.length === 0 && (
                  <TableRow>
                    <TableCell colSpan={3}>{t("dashboard.noSales")}</TableCell>
                  </TableRow>
                )}
              </TableBody>
            </Table>
          </CardContent>
        </Card>

        {data?.accounts && (
          <Card>
            <CardContent sx={{ p: 3 }}>
              <Typography variant="h6" sx={{ mb: 2 }}>
                {t("dashboard.accounts")}
              </Typography>
              <Table size="small">
                <TableBody>
                  {data.accounts.map((account) => (
                    <TableRow key={account.id} hover onClick={() => navigate(`/financial-accounts/show/${account.id}`)} sx={{ cursor: "pointer" }}>
                      <TableCell>{account.name}</TableCell>
                      <TableCell align="right" sx={{ color: Number(account.balance) < 0 ? "error.main" : undefined }}>
                        {formatMoney(account.balance)}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </CardContent>
          </Card>
        )}
      </Box>
    </Box>
  );
};
