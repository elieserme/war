import { BrowserRouter, Navigate, Outlet, Route, Routes } from "react-router-dom";

import { Box, CircularProgress, CssBaseline, ThemeProvider } from "@mui/material";

import { AuthProvider, useAuth } from "./auth";
import { Layout } from "./components/Layout";
import { ScrollbarsWhileScrolling } from "./components/ScrollbarsWhileScrolling";
import { AuditList } from "./pages/Audit";
import { CompanyList, CompanyShow } from "./pages/Companies";
import { FiscalPage } from "./pages/Fiscal";
import { InvoiceList } from "./pages/Invoices";
import { Login } from "./pages/Login";
import { MyAccount } from "./pages/MyAccount";
import { OperatorList } from "./pages/Operators";
import { PlanList } from "./pages/Plans";
import { SupportList, SupportShow } from "./pages/Support";
import { UserList, UserShow } from "./pages/Users";
import { MODE_STORAGE_KEY, theme } from "./theme";

/** Only a signed-in account goes past; the login only without one. */
const Guard = ({ signedIn }: { signedIn: boolean }) => {
  const { account } = useAuth();
  if (account === undefined) {
    return (
      <Box sx={{ minHeight: "100vh", display: "grid", placeItems: "center" }}>
        <CircularProgress />
      </Box>
    );
  }
  if (signedIn && !account) return <Navigate to="/login" replace />;
  if (!signedIn && account) return <Navigate to="/" replace />;
  return <Outlet />;
};

/**
 * The console of the platform (docs/10 §5): who runs the SaaS sees and manages the
 * companies, the user accounts, the operators and the audit. The screens of a company are
 * in the frontend.
 */
export const App = () => (
  <ThemeProvider theme={theme} defaultMode="system" modeStorageKey={MODE_STORAGE_KEY}>
    <CssBaseline />
    <ScrollbarsWhileScrolling />
    <AuthProvider>
      <BrowserRouter>
        <Routes>
          <Route element={<Guard signedIn={false} />}>
            <Route path="/login" element={<Login />} />
          </Route>
          <Route element={<Guard signedIn />}>
            <Route element={<Layout />}>
              <Route index element={<Navigate to="/companies" replace />} />
              <Route path="/companies" element={<CompanyList />} />
              <Route path="/companies/:id" element={<CompanyShow />} />
              <Route path="/users" element={<UserList />} />
              <Route path="/users/:id" element={<UserShow />} />
              <Route path="/invoices" element={<InvoiceList />} />
              <Route path="/fiscal" element={<FiscalPage />} />
              <Route path="/support" element={<SupportList />} />
              <Route path="/support/:id" element={<SupportShow />} />
              <Route path="/plans" element={<PlanList />} />
              <Route path="/operators" element={<OperatorList />} />
              <Route path="/audit" element={<AuditList />} />
              <Route path="/account" element={<MyAccount />} />
              <Route path="*" element={<Navigate to="/companies" replace />} />
            </Route>
          </Route>
        </Routes>
      </BrowserRouter>
    </AuthProvider>
  </ThemeProvider>
);
