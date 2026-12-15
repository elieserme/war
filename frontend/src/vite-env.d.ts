/// <reference types="vite/client" />

interface ImportMetaEnv {
  readonly VITE_APP_NAME?: string;
  readonly VITE_APP_VERSION?: string;
  /** The API, e.g. https://api.decisao.net/v1; empty: /api/v1 through the proxy of Vite. */
  readonly VITE_API_URL?: string;
  /** The sign in with Google (02 §5.7): the OAuth client id of the web; empty, no button. */
  readonly VITE_GOOGLE_CLIENT_ID?: string;
  /** The sign in with Apple: the Services ID of the web and its return URL (default: /auth/signin); empty, no button. */
  readonly VITE_APPLE_CLIENT_ID?: string;
  readonly VITE_APPLE_REDIRECT_URI?: string;
}
