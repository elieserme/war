import { useState, type ReactNode } from "react";
import { NavLink, Outlet, useNavigate } from "react-router-dom";

import {
  ApartmentOutlined,
  SellOutlined,
  ReceiptLongOutlined,
  RequestQuoteOutlined,
  SupportAgentOutlined,
  HistoryOutlined,
  LogoutOutlined,
  MailOutlineOutlined,
  ManageAccountsOutlined,
  MenuOutlined,
  PeopleAltOutlined,
  ShieldOutlined,
  HandshakeOutlined,
  InsightsOutlined,
  AssessmentOutlined,
} from "@mui/icons-material";
import {
  AppBar,
  Box,
  Divider,
  Drawer,
  IconButton,
  List,
  ListItemButton,
  ListItemIcon,
  ListItemText,
  Menu,
  MenuItem,
  Toolbar,
  Tooltip,
  Typography,
  useMediaQuery,
  useTheme,
} from "@mui/material";

import { useAuth } from "../auth";
import { BrandLogo } from "./Brand";
import { ThemeModeButton } from "./ThemeModeButton";

const WIDTH = 240;

const MENU: { to: string; label: string; icon: ReactNode; operatorOnly?: boolean; partnerOnly?: boolean }[] = [
  { to: "/partner", label: "Portal do parceiro", icon: <HandshakeOutlined />, partnerOnly: true },
  { to: "/dashboard", label: "Painel", icon: <InsightsOutlined />, operatorOnly: true },
  { to: "/companies", label: "Empresas", icon: <ApartmentOutlined />, operatorOnly: true },
  { to: "/users", label: "Contas de usuário", icon: <PeopleAltOutlined />, operatorOnly: true },
  { to: "/support", label: "Suporte", icon: <SupportAgentOutlined />, operatorOnly: true },
  { to: "/contacts", label: "Contatos", icon: <MailOutlineOutlined />, operatorOnly: true },
  { to: "/invoices", label: "Faturas", icon: <ReceiptLongOutlined />, operatorOnly: true },
  { to: "/fiscal", label: "Fiscal", icon: <RequestQuoteOutlined />, operatorOnly: true },
  { to: "/plans", label: "Planos", icon: <SellOutlined />, operatorOnly: true },
  { to: "/partners", label: "Parceiros", icon: <HandshakeOutlined />, operatorOnly: true },
  { to: "/reports", label: "Relatórios", icon: <AssessmentOutlined />, operatorOnly: true },
  { to: "/operators", label: "Operadores", icon: <ShieldOutlined />, operatorOnly: true },
  { to: "/audit", label: "Auditoria", icon: <HistoryOutlined />, operatorOnly: true },
];

/** The console of the platform: the menu on the side, the account on the top. */
export const Layout = () => {
  const theme = useTheme();
  const wide = useMediaQuery(theme.breakpoints.up("md"));
  const [open, setOpen] = useState(false);
  const [anchor, setAnchor] = useState<HTMLElement | null>(null);
  const { account, signOut } = useAuth();
  const navigate = useNavigate();

  const drawer = (
    <Box sx={{ display: "flex", flexDirection: "column", height: "100%" }}>
      <Toolbar sx={{ gap: 1 }}>
        <BrandLogo sx={{ width: 120, height: "auto" }} />
        <Typography variant="caption" color="text.secondary" sx={{ ml: 0.5 }}>
          Plataforma
        </Typography>
      </Toolbar>
      <Divider />
      <List sx={{ px: 1 }}>
        {MENU.filter((item) => (!item.operatorOnly || account?.role === "operator") && (!item.partnerOnly || account?.role === "partner")).map((item) => (
          <ListItemButton
            key={item.to}
            component={NavLink}
            to={item.to}
            onClick={() => setOpen(false)}
            sx={{ borderRadius: 2, mb: 0.5, "&.active": { bgcolor: "action.selected", color: "primary.main" } }}
          >
            <ListItemIcon sx={{ minWidth: 36, color: "inherit" }}>{item.icon}</ListItemIcon>
            <ListItemText primary={item.label} />
          </ListItemButton>
        ))}
      </List>
    </Box>
  );

  return (
    <Box sx={{ display: "flex", minHeight: "100vh", bgcolor: "background.default" }}>
      <Drawer
        variant={wide ? "permanent" : "temporary"}
        open={wide || open}
        onClose={() => setOpen(false)}
        sx={{ width: wide ? WIDTH : 0, flexShrink: 0, "& .MuiDrawer-paper": { width: WIDTH, boxSizing: "border-box" } }}
      >
        {drawer}
      </Drawer>
      <Box sx={{ flexGrow: 1, minWidth: 0 }}>
        <AppBar position="sticky" elevation={0}>
          <Toolbar sx={{ gap: 1 }}>
            {!wide && (
              <IconButton edge="start" color="inherit" aria-label="Menu" onClick={() => setOpen(true)}>
                <MenuOutlined />
              </IconButton>
            )}
            <Box sx={{ flexGrow: 1 }} />
            <ThemeModeButton />
            <Tooltip title="Minha conta">
              <IconButton color="inherit" onClick={(event) => setAnchor(event.currentTarget)} aria-label="Minha conta">
                <ManageAccountsOutlined />
              </IconButton>
            </Tooltip>
            <Menu anchorEl={anchor} open={!!anchor} onClose={() => setAnchor(null)}>
              <Box sx={{ px: 2, py: 1 }}>
                <Typography variant="subtitle2">{account?.name}</Typography>
                <Typography variant="caption" color="text.secondary">
                  {account?.email}
                </Typography>
              </Box>
              <Divider />
              <MenuItem
                onClick={() => {
                  setAnchor(null);
                  navigate("/account");
                }}
              >
                Minha conta
              </MenuItem>
              <MenuItem
                onClick={() => {
                  setAnchor(null);
                  void signOut();
                }}
              >
                <LogoutOutlined fontSize="small" sx={{ mr: 1 }} /> Sair
              </MenuItem>
            </Menu>
          </Toolbar>
        </AppBar>
        <Box component="main" sx={{ p: { xs: 2, md: 3 }, maxWidth: 1400, mx: "auto" }}>
          <Outlet />
        </Box>
      </Box>
    </Box>
  );
};

/** The title of a page, with its actions on the right. */
export const PageHeader = ({ title, subtitle, actions }: { title: ReactNode; subtitle?: ReactNode; actions?: ReactNode }) => (
  <Box sx={{ display: "flex", alignItems: { sm: "center" }, flexDirection: { xs: "column", sm: "row" }, gap: 2, mb: 3 }}>
    <Box sx={{ flexGrow: 1, minWidth: 0 }}>
      <Typography variant="h5">{title}</Typography>
      {subtitle && (
        <Typography variant="body2" color="text.secondary">
          {subtitle}
        </Typography>
      )}
    </Box>
    {actions && <Box sx={{ display: "flex", gap: 1, flexWrap: "wrap" }}>{actions}</Box>}
  </Box>
);
