/// <reference types="vite/client" />

interface ImportMetaEnv {
  readonly VITE_APP_NAME?: string;
  readonly VITE_APP_VERSION?: string;
  /** The API, e.g. https://api.decisao.net/v1; empty: /api/v1 through the proxy of Vite. */
  readonly VITE_API_URL?: string;
  readonly VITE_ADMIN_URL?: string;
}
