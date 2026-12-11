import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { ForgotPassword } from './forgot-password';

function mount(requestPasswordReset: ReturnType<typeof vi.fn>) {
  TestBed.configureTestingModule({
    imports: [ForgotPassword],
    providers: [provideRouter([]), { provide: AuthService, useValue: { requestPasswordReset } }],
  });
  const fixture = TestBed.createComponent(ForgotPassword);
  fixture.detectChanges();
  return fixture;
}

describe('ForgotPassword (forgot-password step 1)', () => {
  it('does not call the API for an invalid email', () => {
    const request = vi.fn();
    const fixture = mount(request);
    fixture.componentInstance.form.setValue({ email: 'not-an-email' });
    fixture.componentInstance.submit();
    expect(request).not.toHaveBeenCalled();
  });

  it('sends the trimmed email and shows the generic confirmation', () => {
    const request = vi.fn().mockReturnValue(of({ message: 'ok' }));
    const fixture = mount(request);
    fixture.componentInstance.form.setValue({ email: 'ravi@selloramart.in' });
    fixture.componentInstance.submit();
    fixture.detectChanges();

    expect(request).toHaveBeenCalledWith('ravi@selloramart.in');
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="forgot-password-sent"]')?.textContent).toContain('your administrator has been asked');
  });

  it('explains a rate-limited request and keeps the form', () => {
    const request = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({ status: 429 })));
    const fixture = mount(request);
    fixture.componentInstance.form.setValue({ email: 'ravi@selloramart.in' });
    fixture.componentInstance.submit();
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('.error-banner')?.textContent).toContain('Too many requests');
    expect(fixture.componentInstance.submitted()).toBe(false);
  });
});
