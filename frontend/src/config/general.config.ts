/** Settings of the app, from the VITE_* variables of the build (06 §11). */
export const generalSettings = {
  appName: (import.meta.env.VITE_APP_NAME as string | undefined) || 'decisao.net',
  appVersion: (import.meta.env.VITE_APP_VERSION as string | undefined) || '0.1.0',
  /** The admin panel (Administração ↗ in the menu, admin and owner only). */
  adminUrl: (import.meta.env.VITE_ADMIN_URL as string | undefined) || 'http://localhost:5173',
};
