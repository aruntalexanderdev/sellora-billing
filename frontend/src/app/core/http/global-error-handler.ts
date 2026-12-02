import { HttpErrorResponse } from '@angular/common/http';
import { ErrorHandler, Injectable, inject } from '@angular/core';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { toProblem, problemMessage } from './api-errors';

/** Branch/context codes the error interceptor already handles (redirect or its own toast). */
const HANDLED_CODES = new Set(['branch_required', 'no_branch_access', 'branch_header_invalid', 'branch_access_denied', 'company_scope_denied', 'company_context_invalid', 'invalid_refresh_token']);

/** The HTTP error inside whatever reached the handler (a rejected promise wraps it in `rejection`, some paths in `originalError`). */
export function findHttpError(error: unknown, depth = 0): HttpErrorResponse | null {
  if (error instanceof HttpErrorResponse) return error;
  if (!error || typeof error !== 'object' || depth > 3) return null;
  const e = error as { rejection?: unknown; originalError?: unknown; error?: unknown };
  return findHttpError(e.rejection, depth + 1) ?? findHttpError(e.originalError, depth + 1);
}

/** True when the interceptor/auth layer already told the user (or redirected), so the safety net must stay quiet. */
export function alreadyHandled(error: HttpErrorResponse): boolean {
  const code = toProblem(error)?.code;
  if (error.status === 401) return true; // session end: the auth interceptor signs out / refreshes
  if (code && HANDLED_CODES.has(code)) return true;
  if (error.status === 403 && !code) return true; // FORBIDDEN_MESSAGE toast + resync
  if (error.status === 409) return true; // CONFLICT_MESSAGE toast
  return false;
}

/**
 * Safety net for API errors no screen handled (a `subscribe` without an error callback, a rejected promise): the user gets a
 * readable error toast with the support reference instead of a silent failure. Screens that handle their errors are unaffected
 * (their errors never reach here). Everything else goes to Angular's default handler (console).
 */
@Injectable()
export class AppErrorHandler extends ErrorHandler {
  private readonly toast = inject(ToastService);

  override handleError(error: unknown): void {
    const http = findHttpError(error);
    if (http) {
      if (!alreadyHandled(http)) this.toast.error(problemMessage(toProblem(http)));
      console.warn('Unhandled API error', http.status, http.url);
      return;
    }
    super.handleError(error);
  }
}
