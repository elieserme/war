import { useCustom } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";

import { Box, Button, Card, CardActionArea, CardContent, Chip, Stack, Typography } from "@mui/material";
import { AddOutlined } from "@mui/icons-material";

import { UserName } from "../../crud/display";
import { useEnumLabel } from "../../enums";
import { formatDateTime, formatMoney } from "../../format";
import { useCan } from "../../history";

interface BoardCard {
  id: string;
  code: string;
  priority: string;
  customerName: string;
  technicianId: string | null;
  promisedAt: string | null;
  overdue: boolean;
  total: string;
}

interface BoardColumn {
  status: string;
  count: number;
  orders: BoardCard[];
}

const PRIORITY_COLORS = { low: "default", normal: "info", high: "warning", urgent: "error" } as const;

/** The open service orders by status (GET /service-orders/board, 04 §9). */
export const ServiceOrderBoard = () => {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const canCreate = useCan("service_orders.create");
  const { data, isLoading } = useCustom<BoardColumn[]>({ url: "/service-orders/board", method: "get" });
  const columns = data?.data ?? [];

  return (
    <Box>
      <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mb: 2 }}>
        <Typography variant="h5">{t("serviceOrders.board")}</Typography>
        <Stack direction="row" spacing={1}>
          <Button component={Link} to="/service-orders">
            {t("serviceOrders.titles.list")}
          </Button>
          {canCreate && (
            <Button component={Link} to="/service-orders/create" variant="contained" startIcon={<AddOutlined />}>
              {t("serviceOrders.titles.create")}
            </Button>
          )}
        </Stack>
      </Stack>
      {isLoading && <Typography color="text.secondary">{t("loading")}</Typography>}
      <Box data-scroll-hint sx={{ display: "flex", gap: 2, overflowX: "auto", pb: 2, alignItems: "flex-start" }}>
        {columns.map((column) => (
          <Box key={column.status} sx={{ minWidth: 260, width: 260, flexShrink: 0 }}>
            <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mb: 1, px: 0.5 }}>
              <Typography variant="subtitle2">{label("serviceOrderStatus", column.status)}</Typography>
              <Chip size="small" label={column.count} />
            </Stack>
            <Stack spacing={1}>
              {column.orders.map((order) => (
                <Card key={order.id} sx={{ borderLeft: 4, borderColor: order.overdue ? "error.main" : "transparent" }}>
                  <CardActionArea component={Link} to={`/service-orders/show/${order.id}`}>
                    <CardContent sx={{ p: 1.5, "&:last-child": { pb: 1.5 } }}>
                      <Stack direction="row" justifyContent="space-between" alignItems="center">
                        <Typography variant="subtitle2">{order.code}</Typography>
                        <Chip size="small" variant="outlined" color={PRIORITY_COLORS[order.priority as keyof typeof PRIORITY_COLORS] ?? "default"}
                          label={label("serviceOrderPriority", order.priority)} />
                      </Stack>
                      <Typography variant="body2" sx={{ mt: 0.5 }}>
                        {order.customerName}
                      </Typography>
                      <Typography variant="caption" color="text.secondary" component="div">
                        {order.technicianId ? <UserName id={order.technicianId} /> : t("serviceOrders.noTechnician")}
                      </Typography>
                      <Stack direction="row" justifyContent="space-between" sx={{ mt: 0.5 }}>
                        <Typography variant="caption" color={order.overdue ? "error.main" : "text.secondary"}>
                          {order.promisedAt ? formatDateTime(order.promisedAt) : ""}
                        </Typography>
                        <Typography variant="caption">{formatMoney(order.total)}</Typography>
                      </Stack>
                    </CardContent>
                  </CardActionArea>
                </Card>
              ))}
              {column.orders.length === 0 && (
                <Typography variant="caption" color="text.secondary" sx={{ px: 0.5 }}>
                  {t("serviceOrders.emptyColumn")}
                </Typography>
              )}
            </Stack>
          </Box>
        ))}
      </Box>
    </Box>
  );
};
