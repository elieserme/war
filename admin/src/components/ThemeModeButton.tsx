import { useState } from "react";
import { useTranslation } from "react-i18next";

import { Check, DarkModeOutlined, LightModeOutlined, SettingsBrightnessOutlined } from "@mui/icons-material";
import { IconButton, ListItemIcon, ListItemText, Menu, MenuItem, Tooltip } from "@mui/material";
import { useColorScheme } from "@mui/material/styles";

const MODES = [
  { mode: "light", icon: LightModeOutlined },
  { mode: "dark", icon: DarkModeOutlined },
  { mode: "system", icon: SettingsBrightnessOutlined },
] as const;

/** The theme of the admin: light, dark or the one of the system (kept in the browser). */
export const ThemeModeButton = () => {
  const { t } = useTranslation();
  const { mode, setMode } = useColorScheme();
  const [anchor, setAnchor] = useState<HTMLElement | null>(null);
  const current = MODES.find((item) => item.mode === mode) ?? MODES[2];
  const Icon = current.icon;

  return (
    <>
      <Tooltip title={t("header.theme.title")}>
        <IconButton
          onClick={(event) => setAnchor(event.currentTarget)}
          aria-label={t("header.theme.title")}
          aria-haspopup="menu"
          aria-expanded={!!anchor}
          color="inherit"
        >
          <Icon />
        </IconButton>
      </Tooltip>
      <Menu anchorEl={anchor} open={!!anchor} onClose={() => setAnchor(null)} anchorOrigin={{ vertical: "bottom", horizontal: "right" }} transformOrigin={{ vertical: "top", horizontal: "right" }}>
        {MODES.map((item) => (
          <MenuItem
            key={item.mode}
            selected={item.mode === current.mode}
            onClick={() => {
              setMode(item.mode);
              setAnchor(null);
            }}
          >
            <ListItemIcon>
              <item.icon fontSize="small" />
            </ListItemIcon>
            <ListItemText>{t(`header.theme.${item.mode}`)}</ListItemText>
            {item.mode === current.mode && <Check fontSize="small" sx={{ ml: 2 }} />}
          </MenuItem>
        ))}
      </Menu>
    </>
  );
};
