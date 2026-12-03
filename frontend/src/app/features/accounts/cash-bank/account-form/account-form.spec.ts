import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { AccountForm } from './account-form';
import { CashBankService } from '../cash-bank.service';

function setup() {
  const create = vi.fn(() => of({}));
  TestBed.configureTestingModule({
    imports: [AccountForm],
    providers: [
      provideRouter([{ path: '**', children: [] }]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({}) } } },
      { provide: CashBankService, useValue: { create } },
    ],
  });
  const fixture = TestBed.createComponent(AccountForm);
  fixture.detectChanges();
  return { fixture, cmp: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, create };
}

describe('AccountForm overdraft limit', () => {
  it('is hidden for cash and forced to 0 on submit', () => {
    const { cmp, fixture, el, create } = setup();
    cmp.form.patchValue({ name: 'Drawer', overdraftLimit: 500 });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="overdraft-limit"]')).toBeNull();
    cmp.submit();
    expect((create.mock.calls[0] as unknown[])[0]).toMatchObject({ kind: 'Cash', overdraftLimit: 0 });
  });

  it('is shown and sent for a bank account', () => {
    const { cmp, fixture, el, create } = setup();
    cmp.form.patchValue({ name: 'HDFC', kind: 'Bank', overdraftLimit: 500 });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="overdraft-limit"]')).not.toBeNull();
    cmp.submit();
    expect((create.mock.calls[0] as unknown[])[0]).toMatchObject({ kind: 'Bank', overdraftLimit: 500 });
  });
});

describe('AccountForm UPI VPA', () => {
  it('is hidden for cash and never sent', () => {
    const { cmp, fixture, el, create } = setup();
    cmp.form.patchValue({ name: 'Drawer', upiVpa: 'shop@okhdfc', upiPayeeName: 'Shop' });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="upi-vpa"]')).toBeNull();
    cmp.submit();
    expect((create.mock.calls[0] as unknown[])[0]).toMatchObject({ kind: 'Cash', upiVpa: null, upiPayeeName: null });
  });

  it('is sent with the payee name for a bank account', () => {
    const { cmp, fixture, el, create } = setup();
    cmp.form.patchValue({ name: 'HDFC', kind: 'Bank', upiVpa: ' Shop@OkHDFC ', upiPayeeName: ' Shop ' });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="upi-vpa"]')).not.toBeNull();
    cmp.submit();
    expect((create.mock.calls[0] as unknown[])[0]).toMatchObject({ kind: 'Bank', upiVpa: 'Shop@OkHDFC', upiPayeeName: 'Shop' });
  });

  it('allows a bank account without any VPA', () => {
    const { cmp, create } = setup();
    cmp.form.patchValue({ name: 'HDFC', kind: 'Bank' });
    cmp.submit();
    expect((create.mock.calls[0] as unknown[])[0]).toMatchObject({ upiVpa: null, upiPayeeName: null });
  });

  it('needs both fields or neither, and blocks the save', () => {
    const { cmp, fixture, el, create } = setup();
    cmp.form.patchValue({ name: 'HDFC', kind: 'Bank', upiVpa: 'shop@okhdfc' });
    fixture.detectChanges();
    expect(cmp.form.controls.upiPayeeName.errors?.['upi']).toBeTruthy();
    cmp.submit();
    fixture.detectChanges();
    expect(create).not.toHaveBeenCalled();
    expect(el.querySelector('[data-testid="upi-payee-error"]')).not.toBeNull();

    cmp.form.patchValue({ upiPayeeName: 'Shop' });
    expect(cmp.form.controls.upiVpa.errors).toBeNull();
    expect(cmp.form.controls.upiPayeeName.errors).toBeNull();
  });

  it('rejects a malformed VPA', () => {
    const { cmp } = setup();
    cmp.form.patchValue({ name: 'HDFC', kind: 'Bank', upiVpa: 'not a vpa', upiPayeeName: 'Shop' });
    expect(cmp.form.controls.upiVpa.errors?.['upi']).toMatch(/valid UPI VPA/);
  });

  it('drops the fields when the type is switched back to cash', () => {
    const { cmp } = setup();
    cmp.form.patchValue({ kind: 'Bank', upiVpa: 'shop@okhdfc', upiPayeeName: 'Shop' });
    cmp.form.patchValue({ kind: 'Cash' });
    expect(cmp.form.controls.upiVpa.value).toBe('');
    expect(cmp.form.controls.upiPayeeName.value).toBe('');
  });
});
