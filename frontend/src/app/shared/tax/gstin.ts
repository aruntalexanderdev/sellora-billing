import { AbstractControl, ValidationErrors } from '@angular/forms';

/** Mirrors the backend GstinFormat (PD-D28): state code, 10-character PAN, entity number, "Z", check character. */
export const GSTIN_PATTERN = /^(0[1-9]|[1-3][0-9]|9[79])[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$/;
export const GSTIN_LENGTH = 15;
export const GSTIN_MESSAGE = 'Enter a valid 15-character GSTIN (for example 27ABCDE1234F1Z5).';

/** Trimmed and upper-cased; blank becomes null (the server clears the value on blank). */
export function normalizeGstin(value: string | null | undefined): string | null {
  const t = (value ?? '').trim().toUpperCase();
  return t === '' ? null : t;
}

/** Optional field: empty is valid; otherwise the normalised value must match the GSTIN shape. */
export function gstinValidator(control: AbstractControl): ValidationErrors | null {
  const n = normalizeGstin(control.value as string | null);
  return n === null || GSTIN_PATTERN.test(n) ? null : { gstin: true };
}
