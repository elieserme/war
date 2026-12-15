/**
 * The sign in with Google and with Apple (02 §5.7), optional: the e-mail and password always work.
 * The person signs in at the provider (Google Identity Services, Sign in with Apple JS) and the
 * ID token it gives goes to the API (POST /auth/social to enter, /auth/social/link in Minha conta).
 * Each button shows only when the build has its client id (VITE_GOOGLE_CLIENT_ID,
 * VITE_APPLE_CLIENT_ID); the API also needs it (GOOGLE_CLIENT_IDS, APPLE_CLIENT_IDS).
 */
import { useEffect, useRef, useState } from 'react';
import { LoaderCircle } from '@/components/icons';
import { Button } from '@/components/ui/button';

export type SocialProvider = 'google' | 'apple';

export const providerNames: Record<SocialProvider, string> = { google: 'Google', apple: 'Apple' };

/** The ID token of the provider, with the nonce asked for it */
export interface SocialToken {
  provider: SocialProvider;
  idToken: string;
  nonce: string;
}

const googleClientId = (import.meta.env.VITE_GOOGLE_CLIENT_ID as string | undefined)?.trim() ?? '';
const appleClientId = (import.meta.env.VITE_APPLE_CLIENT_ID as string | undefined)?.trim() ?? '';
const appleRedirect = (import.meta.env.VITE_APPLE_REDIRECT_URI as string | undefined)?.trim() ?? '';

/** The providers this build offers */
export const socialProviders: SocialProvider[] = [
  ...(googleClientId ? (['google'] as const) : []),
  ...(appleClientId ? (['apple'] as const) : []),
];

const scripts = new Map<string, Promise<void>>();

function loadScript(src: string): Promise<void> {
  let loading = scripts.get(src);
  if (!loading) {
    loading = new Promise<void>((resolve, reject) => {
      const script = document.createElement('script');
      script.src = src;
      script.async = true;
      script.onload = () => resolve();
      script.onerror = () => {
        scripts.delete(src);
        reject(new Error(`Não foi possível carregar ${src}`));
      };
      document.head.appendChild(script);
    });
    scripts.set(src, loading);
  }
  return loading;
}

function newNonce(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  return Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
}

interface GoogleIdentity {
  accounts: {
    id: {
      initialize: (options: {
        client_id: string;
        callback: (response: { credential?: string }) => void;
        nonce?: string;
        ux_mode?: 'popup';
        use_fedcm_for_button?: boolean;
      }) => void;
      renderButton: (parent: HTMLElement, options: Record<string, unknown>) => void;
    };
  };
}

interface AppleIdentity {
  auth: {
    init: (options: { clientId: string; scope: string; redirectURI: string; usePopup: boolean; nonce?: string; state?: string }) => void;
    signIn: () => Promise<{ authorization?: { id_token?: string } }>;
  };
}

declare global {
  interface Window {
    google?: GoogleIdentity;
    AppleID?: AppleIdentity;
  }
}

/**
 * The button of Google, drawn by Google Identity Services (its look is Google's rule). Each click
 * asks a token with a new nonce.
 */
function GoogleButton({ label, disabled, onToken }: { label: 'signin' | 'link'; disabled?: boolean; onToken: (token: SocialToken) => void }) {
  const holder = useRef<HTMLDivElement>(null);
  const callback = useRef(onToken);
  callback.current = onToken;
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let cancelled = false;
    loadScript('https://accounts.google.com/gsi/client')
      .then(() => {
        const google = window.google;
        if (cancelled || !google || !holder.current) return;
        const nonce = newNonce();
        google.accounts.id.initialize({
          client_id: googleClientId,
          nonce,
          ux_mode: 'popup',
          use_fedcm_for_button: true,
          callback: (response) => {
            if (response.credential) callback.current({ provider: 'google', idToken: response.credential, nonce });
          },
        });
        google.accounts.id.renderButton(holder.current, {
          type: 'standard',
          theme: 'outline',
          size: 'large',
          shape: 'rectangular',
          text: label === 'link' ? 'continue_with' : 'signin_with',
          logo_alignment: 'center',
          locale: 'pt-BR',
          width: Math.min(400, holder.current.clientWidth || 320),
        });
      })
      .catch(() => !cancelled && setFailed(true));
    return () => {
      cancelled = true;
    };
  }, [label]);

  if (failed) return <p className="text-center text-xs text-muted-foreground">O login com Google não carregou. Use o e-mail e a senha.</p>;
  return (
    <div
      ref={holder}
      aria-label="Entrar com Google"
      className={disabled ? 'pointer-events-none flex min-h-10 w-full justify-center opacity-60' : 'flex min-h-10 w-full justify-center'}
    />
  );
}

function AppleLogo() {
  return (
    <svg viewBox="0 0 384 512" aria-hidden="true" className="size-4 fill-current">
      <path d="M318.7 268.7c-.2-36.7 16.4-64.4 50-84.8-18.8-26.9-47.2-41.7-84.7-44.6-35.5-2.8-74.3 20.7-88.5 20.7-15 0-49.4-19.7-76.4-19.7C63.3 141.2 4 184.8 4 273.5q0 39.3 14.4 81.2c12.8 36.7 59 126.7 107.2 125.2 25.2-.6 43-17.9 75.8-17.9 31.8 0 48.3 17.9 76.4 17.9 48.6-.7 90.4-82.5 102.6-119.3-65.2-30.7-61.7-90-61.7-91.9zm-56.6-164.2c27.3-32.4 24.8-61.9 24-72.5-24.1 1.4-52 16.4-67.9 34.9-17.5 19.8-27.8 44.3-25.6 71.9 26.1 2 49.9-11.4 69.5-34.3z" />
    </svg>
  );
}

/** Asks Apple for an ID token in its popup; null when the person closed it */
async function appleToken(): Promise<SocialToken | null> {
  await loadScript('https://appleid.cdn-apple.com/appleauth/static/jsapi/appleid/1/pt_BR/appleid.auth.js');
  const apple = window.AppleID;
  if (!apple) throw new Error('Não foi possível carregar o login com a Apple.');
  const nonce = newNonce();
  apple.auth.init({
    clientId: appleClientId,
    scope: 'name email',
    redirectURI: appleRedirect || `${window.location.origin}/auth/signin`,
    usePopup: true,
    nonce,
  });
  try {
    const answer = await apple.auth.signIn();
    const idToken = answer.authorization?.id_token;
    return idToken ? { provider: 'apple', idToken, nonce } : null;
  } catch (error) {
    const code = (error as { error?: string } | null)?.error;
    if (code === 'popup_closed_by_user' || code === 'user_cancelled_authorize') return null;
    throw new Error('Não foi possível entrar com a Apple. Tente de novo.');
  }
}

function AppleButton({ label, disabled, onToken, onError }: {
  label: 'signin' | 'link';
  disabled?: boolean;
  onToken: (token: SocialToken) => void;
  onError: (message: string) => void;
}) {
  const [busy, setBusy] = useState(false);
  return (
    <Button
      type="button"
      className="h-10 w-full max-w-[400px] bg-black text-white hover:bg-black/85 dark:bg-white dark:text-black dark:hover:bg-white/85"
      disabled={disabled || busy}
      onClick={async () => {
        setBusy(true);
        try {
          const token = await appleToken();
          if (token) onToken(token);
        } catch (error) {
          onError(error instanceof Error ? error.message : 'Não foi possível entrar com a Apple.');
        } finally {
          setBusy(false);
        }
      }}
    >
      {busy ? <LoaderCircle className="size-4 animate-spin" /> : <AppleLogo />}
      {label === 'link' ? 'Continuar com a Apple' : 'Entrar com a Apple'}
    </Button>
  );
}

/** The button of one provider */
export function SocialButton({ provider, ...props }: {
  provider: SocialProvider;
  label: 'signin' | 'link';
  disabled?: boolean;
  onToken: (token: SocialToken) => void;
  onError: (message: string) => void;
}) {
  return provider === 'google' ? <GoogleButton {...props} /> : <AppleButton {...props} />;
}

/** The buttons of the providers this build offers, under "ou" (none: nothing) */
export function SocialButtons({ disabled, onToken, onError }: {
  disabled?: boolean;
  onToken: (token: SocialToken) => void;
  onError: (message: string) => void;
}) {
  if (socialProviders.length === 0) return null;
  return (
    <div className="space-y-3">
      <div className="flex items-center gap-3 text-xs text-muted-foreground uppercase">
        <span className="h-px flex-1 bg-border" />
        ou
        <span className="h-px flex-1 bg-border" />
      </div>
      <div className="flex flex-col items-center gap-2">
        {socialProviders.map((provider) => (
          <SocialButton key={provider} provider={provider} label="signin" disabled={disabled} onToken={onToken} onError={onError} />
        ))}
      </div>
    </div>
  );
}
