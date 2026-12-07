/**
 * Issue #80 (Option B): business time zone choices for the company and branch forms.
 * '' = automatic (the server derives the zone from the country). Values are IANA ids the server validates.
 */
export interface TimeZoneOption {
  id: string;
  label: string;
}

export const AUTOMATIC_TIME_ZONE = '';

/** The zones of the supported markets (single zone each, no daylight saving). */
export const TIME_ZONE_OPTIONS: readonly TimeZoneOption[] = [
  { id: 'Asia/Kolkata', label: 'India — Asia/Kolkata (UTC+05:30)' },
  { id: 'Asia/Dubai', label: 'UAE — Asia/Dubai (UTC+04:00)' },
  { id: 'Asia/Muscat', label: 'Oman — Asia/Muscat (UTC+04:00)' },
  { id: 'Asia/Riyadh', label: 'Saudi Arabia — Asia/Riyadh (UTC+03:00)' },
  { id: 'Asia/Qatar', label: 'Qatar — Asia/Qatar (UTC+03:00)' },
  { id: 'Asia/Kuwait', label: 'Kuwait — Asia/Kuwait (UTC+03:00)' },
  { id: 'Asia/Bahrain', label: 'Bahrain — Asia/Bahrain (UTC+03:00)' },
];

/** The options for a select; a stored zone outside the list stays selectable so a save does not drop it. */
export function timeZoneOptions(current: string | null | undefined): TimeZoneOption[] {
  const list = [...TIME_ZONE_OPTIONS];
  if (current && !list.some((o) => o.id === current)) list.push({ id: current, label: current });
  return list;
}

/** Label of the automatic choice, with the zone currently in effect when known. */
export function automaticTimeZoneLabel(effective: string | null | undefined): string {
  return effective ? `Automatic (from country) — ${effective}` : 'Automatic (from country)';
}
