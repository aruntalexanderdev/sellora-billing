import { HttpErrorResponse } from '@angular/common/http';
import { environment } from '../../../environments/environment';
import { TestBed } from '@angular/core/testing';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { FORBIDDEN_MESSAGE, NETWORK_MESSAGE, NOT_FOUND_MESSAGE, SERVER_MESSAGE, problemMessage } from './api-errors';
import { AppErrorHandler, alreadyHandled, findHttpError } from './global-error-handler';

const http = (status: number, error: unknown = null, path = '/products') => new HttpErrorResponse({ status, error, url: `${environment.apiBaseUrl}${path}` });

describe('AppErrorHandler (unhandled API errors)', () => {
  let toast: ToastService;
  let handler: AppErrorHandler;
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [AppErrorHandler] });
    toast = TestBed.inject(ToastService);
    handler = TestBed.inject(AppErrorHandler);
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
  });

  it('shows a readable error toast with the support reference for an unhandled 500', () => {
    handler.handleError(http(500, { status: 500, title: 'Something went wrong on our side. Please try again.', traceId: '0HN-1' }));
    const [m] = toast.messages();
    expect(m.kind).toBe('error');
    expect(m.text).toBe('Something went wrong on our side. Please try again.');
    expect(m.ref).toBe('0HN-1');
  });

  it('says the server could not be reached when there is no response', () => {
    handler.handleError(http(0));
    expect(toast.messages()[0].text).toBe(NETWORK_MESSAGE);
  });

  it('finds the HTTP error inside a rejected promise', () => {
    handler.handleError({ rejection: http(404, { status: 404 }) });
    expect(toast.messages()[0].text).toBe(NOT_FOUND_MESSAGE);
  });

  it('stays quiet for errors the interceptor or auth already handled', () => {
    for (const e of [http(401), http(403), http(409), http(403, { code: 'no_branch_access' }), http(400, { code: 'branch_header_invalid' })]) {
      expect(alreadyHandled(e)).toBe(true);
      handler.handleError(e);
    }
    expect(toast.messages()).toEqual([]);
    expect(alreadyHandled(http(400, { title: 'x' }))).toBe(false);
  });

  it('still toasts what the interceptor does not: platform 403/409, a plain 403 on /auth, and branch codes left to the caller', () => {
    expect(alreadyHandled(http(403, null, '/platform/companies'))).toBe(false);
    expect(alreadyHandled(http(409, null, '/platform/units/1'))).toBe(false);
    expect(alreadyHandled(http(403, null, '/auth/switch-company'))).toBe(false);
    expect(alreadyHandled(http(403, { code: 'branch_access_denied' }))).toBe(false);
    expect(alreadyHandled(http(403, { code: 'company_scope_denied' }))).toBe(false);
  });

  it('passes non-HTTP errors to the default handler (no toast)', () => {
    const spy = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    handler.handleError(new Error('boom'));
    expect(toast.messages()).toEqual([]);
    expect(spy).toHaveBeenCalled();
    expect(findHttpError(new Error('x'))).toBeNull();
  });
});

describe('problemMessage friendlier fallbacks', () => {
  it('uses the first field error instead of the generic validation title', () => {
    expect(problemMessage({ status: 400, title: 'One or more validation errors occurred.', errors: { Name: ['Enter a name.'] } })).toBe('Enter a name.');
  });
  it('explains a bare 404 and a bare 5xx', () => {
    expect(problemMessage({ status: 404, title: 'Not Found' })).toBe(NOT_FOUND_MESSAGE);
    expect(problemMessage({ status: 502 })).toBe(SERVER_MESSAGE);
  });
  it('keeps specific server titles and the forbidden message', () => {
    expect(problemMessage({ status: 400, title: 'The batch is closed.' })).toBe('The batch is closed.');
    expect(problemMessage({ status: 403 })).toBe(FORBIDDEN_MESSAGE);
  });
});
