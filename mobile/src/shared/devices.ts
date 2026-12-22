/** The devices of the sessions (Configurações > Sessões). */

/** A short name of the device from its user agent: the app, a browser or the desktop. */
export function deviceOf(userAgent: string | null): string {
  if (!userAgent) return '—';
  const agent = userAgent.toLowerCase();
  if (agent.includes('okhttp') || agent.includes('expo') || agent.includes('cfnetwork') || agent.includes('decisao-mobile')) return 'App';
  if (agent.includes('decisao-desktop')) return 'Desktop';
  if (agent.includes('edg/')) return 'Edge';
  if (agent.includes('chrome/')) return 'Chrome';
  if (agent.includes('firefox/')) return 'Firefox';
  if (agent.includes('safari/')) return 'Safari';
  return userAgent.slice(0, 40) || '—';
}
