import { useState } from "react";

import { Check, DarkModeOutlined, DesktopWindowsOutlined, LightModeOutlined } from "@mui/icons-material";
import { IconButton, ListItemIcon, ListItemText, Menu, MenuItem, Tooltip } from "@mui/material";
import { useColorScheme } from "@mui/material/styles";

const MODES = [
  { mode: "light", icon: LightModeOutlined, label: "Claro" },
  { mode: "dark", icon: DarkModeOutlined, label: "Escuro" },
  { mode: "system", icon: DesktopWindowsOutlined, label: "O do sistema" },
] as const;

/** The theme of the admin: light, dark or the one of the system (kept in the browser). */
export const ThemeModeButton = () => {
  const { mode, setMode } = useColorScheme();
  const [anchor, setAnchor] = useState<HTMLElement | null>(null);
  const current = MODES.find((item) => item.mode === mode) ?? MODES[2];
  const Icon = current.icon;

  return (
    <>
      <Tooltip title={"Tema"}>
        <IconButton
          onClick={(event) => setAnchor(event.currentTarget)}
          aria-label={"Tema"}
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
            <ListItemText>{item.label}</ListItemText>
            {item.mode === current.mode && <Check fontSize="small" sx={{ ml: 2 }} />}
          </MenuItem>
        ))}
      </Menu>
    </>
  );
};
