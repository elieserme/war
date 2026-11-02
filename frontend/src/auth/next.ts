/**
 * The page to go back to after the signin (?next=): only a path of this app, never another
 * site (an open redirect: ?next=https://evil.example or //evil.example).
 */
export function safeNext(next: string | null | undefined): string {
  if (!next || !next.startsWith('/') || next.startsWith('//') || next.startsWith('/\\')) return '/';
  if (next.startsWith('/auth/')) return '/';
  return next;
}
