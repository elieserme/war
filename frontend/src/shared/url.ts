/**
 * Validates that an external URL uses http(s) before assigning it to an anchor or window location,
 * preventing javascript: / data: / file: injection from upstream storage or API responses.
 */
export function safeExternalUrl(raw: string | null | undefined): string | null {
  if (!raw) return null;
  try {
    const parsed = new URL(raw);
    if (parsed.protocol === 'https:' || parsed.protocol === 'http:') return parsed.toString();
  } catch {
    // invalid URL
  }
  return null;
}

/**
 * Opens a blank tab synchronously during a user click (avoiding popup blockers), severs opener,
 * resolves the destination URL asynchronously, validates http(s), and navigates the tab.
 */
export async function openExternalTab(loadUrl: () => Promise<string | null | undefined>): Promise<void> {
  const tab = window.open('', '_blank');
  if (tab) tab.opener = null;
  try {
    const url = safeExternalUrl(await loadUrl());
    if (!url) {
      tab?.close();
      return;
    }
    if (tab) {
      tab.location.href = url;
    } else {
      window.open(url, '_blank', 'noopener,noreferrer');
    }
  } catch (error) {
    tab?.close();
    throw error;
  }
}
