import { ptBR as corePtBR } from "@mui/material/locale";
import { createTheme } from "@mui/material/styles";
import { ptBR as gridPtBR } from "@mui/x-data-grid/locales";

/** The key of the chosen mode (light, dark or system) in localStorage; index.html reads it too. */
export const MODE_STORAGE_KEY = "decisao-admin-mode";

/**
 * Material UI theme for the admin app, light and dark (the mode is chosen in the header:
 * light, dark or the one of the system), with the pt-BR texts of MUI and of the Data Grid.
 * The colors are CSS variables switched by the class "light" or "dark" on <html>.
 */
export const theme = createTheme(
  {
    cssVariables: { colorSchemeSelector: "class" },
    colorSchemes: {
      light: {
        palette: {
          primary: { main: "#2563eb", dark: "#1d4ed8", light: "#60a5fa", contrastText: "#ffffff" },
          secondary: { main: "#7c3aed", contrastText: "#ffffff" },
          background: { default: "#f5f7fb", paper: "#ffffff" },
          success: { main: "#16a34a" },
          warning: { main: "#d97706" },
          error: { main: "#dc2626" },
          divider: "#e5e7eb",
        },
      },
      dark: {
        palette: {
          primary: { main: "#60a5fa", dark: "#3b82f6", light: "#93c5fd", contrastText: "#0b1220" },
          secondary: { main: "#a78bfa", contrastText: "#0b1220" },
          background: { default: "#0b1220", paper: "#111827" },
          success: { main: "#22c55e" },
          warning: { main: "#f59e0b" },
          error: { main: "#f87171" },
          divider: "rgba(255, 255, 255, 0.12)",
        },
      },
    },
    shape: {
      borderRadius: 10,
    },
    typography: {
      fontFamily: '"Inter", "Roboto", "Helvetica", "Arial", sans-serif',
      button: {
        textTransform: "none",
        fontWeight: 600,
      },
      h5: {
        fontWeight: 700,
      },
      h6: {
        fontWeight: 700,
      },
    },
    components: {
      MuiButton: {
        defaultProps: {
          disableElevation: true,
        },
        styleOverrides: {
          root: {
            borderRadius: 8,
          },
        },
      },
      MuiCard: {
        styleOverrides: {
          root: ({ theme }) => ({
            borderRadius: 14,
            boxShadow: "0 1px 3px rgba(16, 24, 40, 0.08), 0 1px 2px rgba(16, 24, 40, 0.04)",
            ...theme.applyStyles("dark", { boxShadow: "none", border: `1px solid ${theme.vars.palette.divider}` }),
          }),
        },
      },
      // The paper of the dark mode without the lighter overlay of the elevation
      MuiPaper: {
        styleOverrides: {
          root: { backgroundImage: "none" },
        },
      },
      MuiTextField: {
        defaultProps: {
          variant: "outlined",
          size: "small",
        },
      },
      MuiAppBar: {
        styleOverrides: {
          root: ({ theme }) => ({
            backgroundColor: theme.vars.palette.background.paper,
            color: theme.vars.palette.text.primary,
            boxShadow: "0 1px 2px rgba(16, 24, 40, 0.06)",
            ...theme.applyStyles("dark", { boxShadow: "none", borderBottom: `1px solid ${theme.vars.palette.divider}` }),
          }),
        },
      },
      MuiChip: {
        styleOverrides: {
          root: {
            borderRadius: 8,
          },
        },
      },
      MuiTooltip: {
        defaultProps: {
          arrow: true,
        },
      },
    },
  },
  corePtBR,
  gridPtBR,
);
