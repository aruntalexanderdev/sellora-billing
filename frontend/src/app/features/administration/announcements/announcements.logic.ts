import { AbstractControl, ValidationErrors, ValidatorFn } from '@angular/forms';
import type { BadgeTone } from '../../../shared/ui/badge/badge';
import type { AnnouncementStatus } from './announcements.models';

/** Plain text only (NT-D39): anything that looks like an HTML tag, comment or closing tag is refused. A lone "<" ("a < b") is fine. */
const HTML_LIKE = /<\s*[a-z/!?]|&#/i; // same as the server: tag openers and numeric character references

export function containsHtml(text: string): boolean {
  return HTML_LIKE.test(text);
}

export const HTML_MESSAGE = 'Use plain text only - HTML tags are not allowed.';

export const noHtmlValidator: ValidatorFn = (c: AbstractControl): ValidationErrors | null =>
  typeof c.value === 'string' && containsHtml(c.value) ? { html: true } : null;

/** Whitespace-only text counts as empty. */
export const notBlankValidator: ValidatorFn = (c: AbstractControl): ValidationErrors | null =>
  typeof c.value === 'string' && c.value.trim() === '' ? { required: true } : null;

/** `datetime-local` value ('YYYY-MM-DDTHH:mm', local time) to a Date; null when empty or invalid. */
export function parseLocal(value: string | null | undefined): Date | null {
  if (!value) return null;
  const d = new Date(value);
  return Number.isNaN(d.getTime()) ? null : d;
}

export function scheduledInFutureValidator(now: () => Date = () => new Date()): ValidatorFn {
  return (c) => {
    const d = parseLocal(c.value as string);
    return d && d.getTime() <= now().getTime() ? { past: true } : null;
  };
}

/** Expiry must be after the scheduled time (or after now when sending immediately). `scheduledField` is a sibling control name. */
export function expiryAfterScheduleValidator(scheduledField: string, now: () => Date = () => new Date()): ValidatorFn {
  return (c) => {
    const exp = parseLocal(c.value as string);
    if (!exp) return null;
    const sched = parseLocal(c.parent?.get(scheduledField)?.value as string);
    const floor = sched ?? now();
    return exp.getTime() <= floor.getTime() ? { beforeSchedule: true } : null;
  };
}

export function toIso(value: string | null | undefined): string | null {
  return parseLocal(value)?.toISOString() ?? null;
}

export const STATUS_TONE: Record<AnnouncementStatus, BadgeTone> = {
  Scheduled: 'info',
  Active: 'good',
  Expired: 'mute',
  Recalled: 'bad',
};

/** A recall only makes sense while the announcement is still visible or about to be; the server enforces sender/Administrator (403). */
export function canRecall(status: AnnouncementStatus): boolean {
  return status === 'Scheduled' || status === 'Active';
}

/** AC37a: "Will reach N users" copy and whether sending is blocked. */
export function reachText(count: number | null): string {
  if (count === null) return 'Choose at least one branch or role to see who will receive this.';
  if (count === 0) return 'Will reach 0 users. Nobody matches these targets, so it cannot be sent.';
  return `Will reach ${count} ${count === 1 ? 'user' : 'users'}`;
}
