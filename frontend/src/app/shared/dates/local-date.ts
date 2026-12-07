/**
 * Issue #80: business dates are calendar dates in local time, never the UTC date.
 * `new Date().toISOString().slice(0, 10)` is the UTC date: between local midnight and 05:30 in India it is still yesterday.
 * Use these for form defaults only; the server re-validates against the branch's business date.
 */

const pad = (n: number) => String(n).padStart(2, '0');

/** A Date's local calendar date as yyyy-MM-dd. */
export function toLocalDate(d: Date): string {
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

/** Today's local calendar date as yyyy-MM-dd. */
export function localDate(now: Date = new Date()): string {
  return toLocalDate(now);
}
