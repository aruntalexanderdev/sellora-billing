import type { FormGroup } from '@angular/forms';
import { applyProblem, toProblem } from '../../core/http/api-errors';
import type { ApiProblem } from '../../core/auth/auth.models';
import { problemText } from '../scope/problem-text';

/** `$.cardNetwork` (a JSON binding failure, CB-D12) lands on the `cardNetwork` control like a field error. */
export function withoutJsonPrefix<T extends ApiProblem | null | undefined>(problem: T): T {
  if (!problem?.errors) return problem;
  const errors: Record<string, string[]> = {};
  for (const [key, messages] of Object.entries(problem.errors ?? {})) errors[key.replace(/^\$\./, '')] = messages;
  return { ...problem, errors } as T;
}

/**
 * Puts the 400 field errors of a payment request (`Reference`, `Utr`, `CardLast4`, `CardNetwork`, `ReceivedOn`,
 * `AccountId`, `PaidAmount`, `Amount`) on the form controls of the same name. Returns the banner text for what has no
 * control (`ExpectedDue`, `Status`, ...) or for an error without fields; null when every error found its control.
 */
export function applyPaymentProblem(form: FormGroup, error: unknown, fallback: string): string | null {
  const problem = toProblem(error);
  if (!problem || Object.keys(problem.errors ?? {}).length === 0) return problemText(error, fallback);
  return applyProblem(form, withoutJsonPrefix(problem));
}
