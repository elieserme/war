/** The first letters of the words of a name ("Ana Maria Souza", 2 → "AM"). */
export function getInitials(name: string | null | undefined, count?: number): string {
  if (!name || typeof name !== 'string') return '';
  const initials = name
    .split(' ')
    .filter(Boolean)
    .map((part) => part[0].toUpperCase());
  return count && count > 0 ? initials.slice(0, count).join('') : initials.join('');
}

/** A file of public/ under the base of the app (VITE_BASE_URL). */
export function toAbsoluteUrl(pathname: string): string {
  const baseUrl = import.meta.env.BASE_URL;
  return baseUrl && baseUrl !== '/' ? baseUrl.replace(/\/$/, '') + pathname : pathname;
}
