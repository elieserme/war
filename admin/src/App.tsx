import { Authenticated, Refine } from "@refinedev/core";
import routerProvider from "@refinedev/react-router-v6";
import { BrowserRouter, Navigate, Outlet, Route, Routes } from "react-router-dom";

import { CssBaseline, ThemeProvider } from "@mui/material";
import {
  ErrorComponent,
  RefineSnackbarProvider,
  ThemedLayoutV2,
  ThemedSiderV2,
  useNotificationProvider,
} from "@refinedev/mui";
import { DashboardOutlined } from "@mui/icons-material";

import { accessControlProvider } from "./accessControlProvider";
import { authProvider } from "./authProvider";
import { dataProvider } from "./dataProvider";
import { i18n, i18nProvider } from "./i18n";
import { MODE_STORAGE_KEY, theme } from "./theme";

import { CompanyTitle } from "./components/CompanyTitle";
import { Header } from "./components/Header";
import { ScrollbarsWhileScrolling } from "./components/ScrollbarsWhileScrolling";
import { DashboardPage } from "./pages/DashboardPage";
import { Login } from "./pages/Login";
import { ProfilePage } from "./pages/profile/ProfilePage";
import { ColorCreate } from "./pages/color/ColorCreate";
import { ColorEdit } from "./pages/color/ColorEdit";
import { ColorList } from "./pages/color/ColorList";
import { ColorShow } from "./pages/color/ColorShow";
import { ColorTrash } from "./pages/color/ColorTrash";
import { BrandCreate } from "./pages/brand/BrandCreate";
import { BrandEdit } from "./pages/brand/BrandEdit";
import { BrandList } from "./pages/brand/BrandList";
import { BrandShow } from "./pages/brand/BrandShow";
import { BrandTrash } from "./pages/brand/BrandTrash";
import { StoreCreate } from "./pages/store/StoreCreate";
import { StoreEdit } from "./pages/store/StoreEdit";
import { StoreList } from "./pages/store/StoreList";
import { StoreShow } from "./pages/store/StoreShow";
import { StoreTrash } from "./pages/store/StoreTrash";
import { MENU, printRoutes, resourceRoutes } from "./resources";

export const resources = [
  {
    name: "dashboard",
    list: "/",
    meta: { label: i18n.t("dashboard.title"), icon: <DashboardOutlined /> },
  },
  ...MENU,
];

export const App = () => (
  <ThemeProvider theme={theme} defaultMode="system" modeStorageKey={MODE_STORAGE_KEY}>
    <CssBaseline />
    <ScrollbarsWhileScrolling />
    <RefineSnackbarProvider>
      <BrowserRouter>
        <Refine
          routerProvider={routerProvider}
          dataProvider={dataProvider}
          authProvider={authProvider}
          accessControlProvider={accessControlProvider}
          i18nProvider={i18nProvider}
          notificationProvider={useNotificationProvider}
          resources={resources}
          options={{
            useNewQueryKeys: true,
            disableTelemetry: true,
          }}
        >
          <Routes>
            <Route path="/login" element={<Login />} />
            <Route element={<Authenticated key="print" fallback={<Navigate to="/login" replace />}><Outlet /></Authenticated>}>
              {printRoutes()}
            </Route>
            <Route
              element={
                <Authenticated key="authenticated" fallback={<Navigate to="/login" replace />}>
                  <ThemedLayoutV2 Header={Header} Sider={ThemedSiderV2} Title={CompanyTitle}>
                    <Outlet />
                  </ThemedLayoutV2>
                </Authenticated>
              }
            >
              <Route index element={<DashboardPage />} />
              <Route path="/profile" element={<ProfilePage />} />
              <Route path="/colors" element={<ColorList />} />
              <Route path="/colors/create" element={<ColorCreate />} />
              <Route path="/colors/edit/:id" element={<ColorEdit />} />
              <Route path="/colors/show/:id" element={<ColorShow />} />
              <Route path="/colors/trash" element={<ColorTrash />} />
              <Route path="/brands" element={<BrandList />} />
              <Route path="/brands/create" element={<BrandCreate />} />
              <Route path="/brands/edit/:id" element={<BrandEdit />} />
              <Route path="/brands/show/:id" element={<BrandShow />} />
              <Route path="/brands/trash" element={<BrandTrash />} />
              <Route path="/stores" element={<StoreList />} />
              <Route path="/stores/create" element={<StoreCreate />} />
              <Route path="/stores/edit/:id" element={<StoreEdit />} />
              <Route path="/stores/show/:id" element={<StoreShow />} />
              <Route path="/stores/trash" element={<StoreTrash />} />
              {resourceRoutes()}
            </Route>
            <Route path="*" element={<ErrorComponent />} />
          </Routes>
        </Refine>
      </BrowserRouter>
    </RefineSnackbarProvider>
  </ThemeProvider>
);
