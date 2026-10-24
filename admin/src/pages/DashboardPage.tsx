import { useList } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import type { ReactNode } from "react";

import {
  Box,
  Card,
  CardActionArea,
  Skeleton,
  Typography,
} from "@mui/material";
import {
  DirectionsCarOutlined,
  PaletteOutlined,
  StoreOutlined,
} from "@mui/icons-material";

import type { Brand, Color, Store } from "../models";

type SummaryCard = {
  label: string;
  description: string;
  icon: ReactNode;
  route: string;
  count?: number;
  loading: boolean;
};

const SummaryCard = ({ label, description, icon, route, count, loading }: SummaryCard) => {
  const navigate = useNavigate();

  return (
    <Card>
      <CardActionArea onClick={() => navigate(route)} sx={{ p: 2.5 }}>
        <Box sx={{ display: "flex", alignItems: "center", gap: 2 }}>
          <Box
            sx={{
              width: 44,
              height: 44,
              borderRadius: 2,
              display: "flex",
              alignItems: "center",
              justifyContent: "center",
              bgcolor: "primary.main",
              color: "primary.contrastText",
            }}
          >
            {icon}
          </Box>
          <Box>
            {loading ? (
              <Skeleton width={48} />
            ) : (
              <Typography variant="h5">{count ?? 0}</Typography>
            )}
            <Typography variant="subtitle2">{label}</Typography>
            <Typography variant="caption" color="text.secondary">
              {description}
            </Typography>
          </Box>
        </Box>
      </CardActionArea>
    </Card>
  );
};

export const DashboardPage = () => {
  const { t } = useTranslation();
  // Only the totals are shown, so a single row per resource is enough
  const colors = useList<Color>({ resource: "colors", pagination: { pageSize: 1 } });
  const brands = useList<Brand>({ resource: "brands", pagination: { pageSize: 1 } });
  const stores = useList<Store>({ resource: "stores", pagination: { pageSize: 1 } });

  return (
    <Box>
      <Typography variant="h5" sx={{ mb: 1 }}>
        {t("dashboard.title")}
      </Typography>
      <Typography variant="body2" color="text.secondary" sx={{ mb: 3 }}>
        {t("dashboard.subtitle")}
      </Typography>

      <Box
        sx={{
          display: "grid",
          gap: 2,
          gridTemplateColumns: "repeat(auto-fit, minmax(260px, 1fr))",
        }}
      >
        <SummaryCard
          label={t("colors.colors")}
          description={t("colors.description")}
          icon={<PaletteOutlined />}
          route="/colors"
          count={colors.data?.total}
          loading={colors.isLoading}
        />
        <SummaryCard
          label={t("brands.brands")}
          description={t("brands.description")}
          icon={<DirectionsCarOutlined />}
          route="/brands"
          count={brands.data?.total}
          loading={brands.isLoading}
        />
        <SummaryCard
          label={t("stores.stores")}
          description={t("stores.description")}
          icon={<StoreOutlined />}
          route="/stores"
          count={stores.data?.total}
          loading={stores.isLoading}
        />
      </Box>
    </Box>
  );
};
