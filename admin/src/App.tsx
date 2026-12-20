import { Component, lazy, Suspense, type ComponentType, type ReactNode } from "react";
import { BrowserRouter, Link, Navigate, Outlet, Route, Routes } from "react-router-dom";

import { Alert, Box, Button, CircularProgress, Container, CssBaseline, ThemeProvider } from "@mui/material";

import { AuthProvider, useAuth } from "./auth";
import { nextPlatform } from "./api";
import { RefundReviews } from "./pages/RefundReviews";
import { PlatformAudit } from "./pages/PlatformAudit";
import { Layout } from "./components/Layout";
import { ScrollbarsWhileScrolling } from "./components/ScrollbarsWhileScrolling";
import { MODE_STORAGE_KEY, theme } from "./theme";

function lazyNamed<K extends string, T extends Record<K, ComponentType>>(
  load: () => Promise<T>,
  name: K,
) {
  return lazy(async () => ({ default: (await load())[name] }));
}

const AuditList = lazyNamed(() => import("./pages/Audit"), "AuditList");
const CompanyList = lazyNamed(() => import("./pages/Companies"), "CompanyList");
const CompanyShow = lazyNamed(() => import("./pages/Companies"), "CompanyShow");
const ContactList = lazyNamed(() => import("./pages/Contacts"), "ContactList");
const ContactShow = lazyNamed(() => import("./pages/Contacts"), "ContactShow");
const FiscalPage = lazyNamed(() => import("./pages/Fiscal"), "FiscalPage");
const InvoiceList = lazyNamed(() => import("./pages/Invoices"), "InvoiceList");
const Login = lazyNamed(() => import("./pages/Login"), "Login");
const MyAccount = lazyNamed(() => import("./pages/MyAccount"), "MyAccount");
const OperatorList = lazyNamed(() => import("./pages/Operators"), "OperatorList");
const PlanList = lazyNamed(() => import("./pages/Plans"), "PlanList");
const Dashboard = lazyNamed(() => import("./pages/Dashboard"), "Dashboard");
const Reports = lazyNamed(() => import("./pages/Reports"), "Reports");
const PartnerList = lazyNamed(() => import("./pages/Partners"), "PartnerList");
const PartnerShow = lazyNamed(() => import("./pages/Partners"), "PartnerShow");
const PartnerPortal = lazyNamed(() => import("./pages/Partners"), "PartnerPortal");
const SupportList = lazyNamed(() => import("./pages/Support"), "SupportList");
const SupportShow = lazyNamed(() => import("./pages/Support"), "SupportShow");
const UserList = lazyNamed(() => import("./pages/Users"), "UserList");
const UserShow = lazyNamed(() => import("./pages/Users"), "UserShow");

const PageSpinner = () => (
  <Box sx={{ minHeight: "40vh", display: "grid", placeItems: "center" }}>
    <CircularProgress />
  </Box>
);

class ErrorBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false };
  static getDerivedStateFromError() {
    return { failed: true };
  }
  render() {
    if (!this.state.failed) return this.props.children;
    return (
      <Box sx={{ minHeight: "100vh", display: "grid", placeItems: "center", p: 3 }}>
        <Alert
          severity="error"
          action={
            <Button color="inherit" size="small" onClick={() => window.location.reload()}>
              Recarregar
            </Button>
          }
        >
          Ocorreu um erro inesperado na interface. Recarregue a página para continuar.
        </Alert>
      </Box>
    );
  }
}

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

/** The home of the account: the companies for an operator, the portal for a partner. */
const Home = () => {
  const { account } = useAuth();
  return <Navigate to={account?.role === "partner" ? "/partner" : "/dashboard"} replace />;
};

/** The portal: only a partner's account. */
const PartnerGuard = () => {
  const { account } = useAuth();
  if (account?.role !== "partner") return <Navigate to="/" replace />;
  return <Outlet />;
};

/** Only platform operators can access operator-only routes (non-operators land on /account). */
const OperatorGuard = () => {
  const { account } = useAuth();
  if (!account) return <Navigate to="/login" replace />;
  if (account.role === "partner") return <Navigate to="/partner" replace />;
  if (account.role !== "operator") {
    return (
      <Box sx={{ p: 3 }}>
        <Alert severity="warning">
          Esta área é restrita a operadores da plataforma. Acesse <strong>Minha conta</strong> para gerenciar suas credenciais.
        </Alert>
      </Box>
    );
  }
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
    <ErrorBoundary>
      <AuthProvider>
        <BrowserRouter>
          <Suspense fallback={<PageSpinner />}>
            <Routes>
              <Route element={<Guard signedIn={false} />}>
                <Route path="/login" element={<Login />} />
              </Route>
              <Route element={<Guard signedIn />}>
                {nextPlatform ? <>
                  <Route path="/audit" element={<PlatformAudit />} />
                  <Route path="/operators" element={<Container maxWidth="lg" sx={{ py: 5 }}>
                    <Button component={Link} to="/">Voltar aos reembolsos</Button>
                    <OperatorList />
                  </Container>} />
                  <Route path="/account" element={<Container maxWidth="md" sx={{ py: 5 }}>
                    <Button component={Link} to="/">Voltar aos reembolsos</Button>
                    <MyAccount />
                  </Container>} />
                  <Route path="*" element={<RefundReviews />} />
                </> : <Route element={<Layout />}>
                  <Route path="/account" element={<MyAccount />} />
                  <Route index element={<Home />} />
                  <Route element={<PartnerGuard />}>
                    <Route path="/partner" element={<PartnerPortal />} />
                  </Route>
                  <Route element={<OperatorGuard />}>
                    <Route path="/companies" element={<CompanyList />} />
                    <Route path="/companies/:id" element={<CompanyShow />} />
                    <Route path="/users" element={<UserList />} />
                    <Route path="/users/:id" element={<UserShow />} />
                    <Route path="/invoices" element={<InvoiceList />} />
                    <Route path="/fiscal" element={<FiscalPage />} />
                    <Route path="/support" element={<SupportList />} />
                    <Route path="/support/:id" element={<SupportShow />} />
                    <Route path="/contacts" element={<ContactList />} />
                    <Route path="/contacts/:id" element={<ContactShow />} />
                    <Route path="/plans" element={<PlanList />} />
                    <Route path="/dashboard" element={<Dashboard />} />
                    <Route path="/reports" element={<Reports />} />
                    <Route path="/partners" element={<PartnerList />} />
                    <Route path="/partners/:id" element={<PartnerShow />} />
                    <Route path="/operators" element={<OperatorList />} />
                    <Route path="/audit" element={<AuditList />} />
                    <Route path="*" element={<Navigate to="/" replace />} />
                  </Route>
                </Route>}
              </Route>
            </Routes>
          </Suspense>
        </BrowserRouter>
      </AuthProvider>
    </ErrorBoundary>
  </ThemeProvider>
);
