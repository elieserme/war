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
import { DashboardOutlined, PaletteOutlined, DirectionsCarOutlined, StoreOutlined } from "@mui/icons-material";

import { authProvider } from "./authProvider";
import { dataProvider } from "./dataProvider";
import { theme } from "./theme";

import { CompanyTitle } from "./components/CompanyTitle";
import { Header } from "./components/Header";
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

export const resources = [
  {
    name: "dashboard",
    list: "/",
    meta: { label: "Dashboard", icon: <DashboardOutlined /> },
  },
  {
    name: "color",
    list: "/color",
    create: "/color/create",
    edit: "/color/edit/:id",
    show: "/color/show/:id",
    meta: { label: "Colors", icon: <PaletteOutlined /> },
  },
  {
    name: "brand",
    list: "/brand",
    create: "/brand/create",
    edit: "/brand/edit/:id",
    show: "/brand/show/:id",
    meta: { label: "Brands", icon: <DirectionsCarOutlined /> },
  },
  {
    name: "store",
    list: "/store",
    create: "/store/create",
    edit: "/store/edit/:id",
    show: "/store/show/:id",
    meta: { label: "Stores", icon: <StoreOutlined /> },
  },
];

export const App = () => (
  <ThemeProvider theme={theme}>
    <CssBaseline />
    <RefineSnackbarProvider>
      <BrowserRouter>
        <Refine
          routerProvider={routerProvider}
          dataProvider={dataProvider}
          authProvider={authProvider}
          notificationProvider={useNotificationProvider}
          resources={resources}
          options={{
            useNewQueryKeys: true,
            disableTelemetry: true,
          }}
        >
          <Routes>
            <Route path="/login" element={<Login />} />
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
              <Route path="/color" element={<ColorList />} />
              <Route path="/color/create" element={<ColorCreate />} />
              <Route path="/color/edit/:id" element={<ColorEdit />} />
              <Route path="/color/show/:id" element={<ColorShow />} />
              <Route path="/color/trash" element={<ColorTrash />} />
              <Route path="/brand" element={<BrandList />} />
              <Route path="/brand/create" element={<BrandCreate />} />
              <Route path="/brand/edit/:id" element={<BrandEdit />} />
              <Route path="/brand/show/:id" element={<BrandShow />} />
              <Route path="/brand/trash" element={<BrandTrash />} />
              <Route path="/store" element={<StoreList />} />
              <Route path="/store/create" element={<StoreCreate />} />
              <Route path="/store/edit/:id" element={<StoreEdit />} />
              <Route path="/store/show/:id" element={<StoreShow />} />
              <Route path="/store/trash" element={<StoreTrash />} />
            </Route>
            <Route path="*" element={<ErrorComponent />} />
          </Routes>
        </Refine>
      </BrowserRouter>
    </RefineSnackbarProvider>
  </ThemeProvider>
);
