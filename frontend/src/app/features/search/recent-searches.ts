/**
 * BR12: recent searches live only in this browser, keyed per user + company, so switching company or user never shows
 * another's history. Every storage access is guarded: a blocked or full storage just means "no history".
 */
const PREFIX = 'sellora.recentSearches.';
export const RECENT_MAX = 8;

const keyOf = (userId: string, companyId: string) => `${PREFIX}${userId}.${companyId}`;

export function readRecentSearches(userId: string, companyId: string): string[] {
  if (!userId || !companyId) return [];
  try {
    const parsed: unknown = JSON.parse(localStorage.getItem(keyOf(userId, companyId)) ?? '[]');
    return Array.isArray(parsed) ? parsed.filter((t): t is string => typeof t === 'string').slice(0, RECENT_MAX) : [];
  } catch {
    return [];
  }
}

/** Adds `term` at the front (case-insensitive de-dupe, capped); returns the new list. */
export function addRecentSearch(userId: string, companyId: string, term: string): string[] {
  const value = term.trim();
  if (!userId || !companyId || !value) return readRecentSearches(userId, companyId);
  const next = [value, ...readRecentSearches(userId, companyId).filter((t) => t.toLowerCase() !== value.toLowerCase())].slice(0, RECENT_MAX);
  try {
    localStorage.setItem(keyOf(userId, companyId), JSON.stringify(next));
  } catch {
    // history is a convenience only
  }
  return next;
}

export function clearRecentSearches(userId: string, companyId: string): void {
  try {
    localStorage.removeItem(keyOf(userId, companyId));
  } catch {
    // ignore
  }
}

/** Logout: removes every user's and company's history key from this browser. */
export function clearAllRecentSearches(): void {
  try {
    const keys: string[] = [];
    for (let i = 0; i < localStorage.length; i++) {
      const k = localStorage.key(i);
      if (k?.startsWith(PREFIX)) keys.push(k);
    }
    for (const k of keys) localStorage.removeItem(k);
  } catch {
    // ignore
  }
}
