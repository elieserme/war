import { useGetIdentity } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";

import { Avatar, Box, Typography } from "@mui/material";

import type { Identity } from "../authProvider";
import { BrandMark } from "./Brand";

/** Sider title: the company logo and trade name; the mark of decisao.net while there is no logo. */
export const CompanyTitle = ({ collapsed }: { collapsed: boolean }) => {
  const { t } = useTranslation();
  const { data: identity } = useGetIdentity<Identity>();
  const company = identity?.company;

  return (
    <Box
      component={Link}
      to="/"
      sx={{ display: "flex", alignItems: "center", gap: 1.25, minWidth: 0, color: "text.primary", textDecoration: "none" }}
    >
      {company?.logoThumbUrl ? (
        <Avatar
          variant="rounded"
          src={company.logoThumbUrl}
          alt={company.tradeName}
          sx={{ width: 32, height: 32, bgcolor: "transparent", "& img": { objectFit: "contain" } }}
        />
      ) : (
        <BrandMark sx={{ width: 28, height: 28, flexShrink: 0 }} />
      )}
      {!collapsed && (
        <Typography variant="h6" noWrap sx={{ fontSize: 16 }}>
          {company?.tradeName ?? t("dashboard.title")}
        </Typography>
      )}
    </Box>
  );
};
