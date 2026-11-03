import { useGetIdentity } from "@refinedev/core";
import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";

import { AppBar, Avatar, Box, IconButton, Toolbar, Tooltip, Typography } from "@mui/material";
import { HamburgerMenu } from "@refinedev/mui";

import type { Identity } from "../authProvider";
import { ThemeModeButton } from "./ThemeModeButton";

/** ThemedHeaderV2 with the avatar linking to the profile page. */
export const Header = () => {
  const { t } = useTranslation();
  const { data: identity } = useGetIdentity<Identity>();

  return (
    <AppBar position="sticky">
      <Toolbar>
        <HamburgerMenu />
        <Box sx={{ flex: 1 }} />
        <Box sx={{ mr: { xs: 1, sm: 2.5 } }}>
          <ThemeModeButton />
        </Box>
        {identity && (
          <Box sx={{ display: "flex", alignItems: "center", gap: 1.5 }}>
            <Box sx={{ textAlign: "right", display: { xs: "none", sm: "block" } }}>
              <Typography variant="subtitle2">{identity.name}</Typography>
              <Typography variant="caption" color="text.secondary">
                {identity.company?.tradeName}
              </Typography>
            </Box>
            <Tooltip title={t("header.profile")}>
              <IconButton component={Link} to="/profile" sx={{ p: 0 }}>
                <Avatar src={identity.avatar} alt={identity.name}>
                  {identity.name.charAt(0).toUpperCase()}
                </Avatar>
              </IconButton>
            </Tooltip>
          </Box>
        )}
      </Toolbar>
    </AppBar>
  );
};
