/** Settings of the app, from the VITE_* variables of the build (06 §11). */
export const generalSettings = {
  appName: (import.meta.env.VITE_APP_NAME as string | undefined) || 'decisao.net',
  appVersion: (import.meta.env.VITE_APP_VERSION as string | undefined) || '0.1.0',
};
