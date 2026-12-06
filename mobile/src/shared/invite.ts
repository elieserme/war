import {WEB_URL} from '../config';

const allowedHost = (() => {
  try {
    return new URL(WEB_URL).host.toLowerCase();
  } catch {
    return 'app.decisao.net';
  }
})();

/**
 * The token of an invitation link (07 §7): the link of the e-mails,
 * https://app.decisao.net/auth/accept-invite?token=..., or decisao://accept-invite?token=...
 */
export function inviteTokenOf(url: string | null | undefined): string | null {
  if (!url) return null;
  const trimmed = url.trim();
  const match = /^(decisao:\/\/|https:\/\/([^/]+)\/auth\/)accept-invite\/?\?(?:[^#]*&)?token=([^&#]+)/.exec(trimmed);
  if (!match) return null;
  const host = match[2];
  if (host && host.toLowerCase() !== allowedHost) return null;
  try {
    return decodeURIComponent(match[3]) || null;
  } catch {
    return null;
  }
}
