/**
 * The token of an invitation link (07 §7): the link of the e-mails,
 * https://app.decisao.net/auth/accept-invite?token=..., or decisao://accept-invite?token=...
 */
export function inviteTokenOf(url: string | null | undefined): string | null {
  if (!url) return null;
  const match = /^(?:decisao:\/\/|https:\/\/[^/]+\/auth\/)accept-invite\/?\?(?:[^#]*&)?token=([^&#]+)/.exec(url.trim());
  if (!match) return null;
  try {
    return decodeURIComponent(match[1]) || null;
  } catch {
    return null;
  }
}
