import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { AccountForm } from './account-form';
import { CashBankService } from '../cash-bank.service';
import { ContextService } from '../../../../core/context/context.service';
import type { FinancialAccount } from '../cash-bank.models';

const MAIN = { id: 'b-main', code: 'MAIN', name: 'Main Branch', isDefault: true };
const NORTH = { id: 'b-north', code: 'NTH', name: 'North Branch', isDefault: false };

interface SetupOptions {
  /** Edit an existing account instead of creating one. */
  account?: Partial<FinancialAccount>;
  scope?: 'CompanyWide' | 'AssignedBranches';
  branches?: { id: string; code: string; name: string; isDefault: boolean }[];
}

function setup(opts: SetupOptions = {}) {
  const create = vi.fn(() => of({}));
  const update = vi.fn(() => of({}));
  const account: FinancialAccount | undefined = opts.account
    ? { id: 'acc-1', name: 'HDFC', kind: 'Bank', reference: null, isActive: true, balance: 0, reconciledBalance: 0, unreconciledCount: 0, overdraftLimit: 0, ...opts.account }
    : undefined;
  TestBed.configureTestingModule({
    imports: [AccountForm],
    providers: [
      provideRouter([{ path: '**', children: [] }]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap(account ? { id: account.id } : {}) } } },
      {
        provide: CashBankService,
        useValue: { create, update, get: vi.fn(() => of(account)), accessibleBranches: vi.fn(() => of(opts.branches ?? [MAIN, NORTH])) },
      },
      {
        provide: ContextService,
        useValue: { accessScope: signal(opts.scope ?? 'CompanyWide').asReadonly(), workingBranch: signal(NORTH).asReadonly() },
      },
    ],
  });
  const fixture = TestBed.createComponent(AccountForm);
  fixture.detectChanges();
  return { fixture, cmp: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, create, update };
}

/** The request body: create(request) / update(id, request). */
const sent = (fn: ReturnType<typeof vi.fn>) => (fn.mock.calls[0] as unknown[]).at(-1) as Record<string, unknown>;

describe('AccountForm branch', () => {
  it('keeps a branch account on its branch when it is edited (the PUT replaces the branch)', () => {
    const { cmp, update } = setup({ account: { branchId: NORTH.id, branchCode: NORTH.code, branchName: NORTH.name } });
    expect(cmp.form.controls.branchId.value).toBe(NORTH.id);
    cmp.form.patchValue({ name: 'HDFC North' });
    cmp.submit();
    expect(sent(update)).toMatchObject({ name: 'HDFC North', branchId: NORTH.id });
  });

  it('keeps a company-level account company-level when it is edited', () => {
    const { cmp, update } = setup({ account: { branchId: null } });
    cmp.submit();
    expect(sent(update)).toMatchObject({ branchId: null });
  });

  it("offers the account's own branch even when the caller can't pick it any more", () => {
    const { cmp, el, fixture } = setup({ account: { branchId: 'b-old', branchCode: 'OLD', branchName: 'Old Branch' }, branches: [MAIN] });
    fixture.detectChanges();
    const options = Array.from(el.querySelectorAll('[data-testid="account-branch"] option')).map((o) => o.textContent?.trim());
    expect(options).toEqual(['Company-level (all branches)', 'Old Branch (OLD)', 'Main Branch (MAIN)']);
    expect(cmp.form.controls.branchId.value).toBe('b-old');
  });

  it('moves the account only when another branch is chosen, and says what that means', () => {
    const { cmp, el, fixture, update } = setup({ account: { branchId: NORTH.id, branchName: NORTH.name } });
    expect(el.querySelector('[data-testid="branch-moved"]')).toBeNull();
    cmp.form.controls.branchId.setValue(MAIN.id);
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="branch-moved"]')).not.toBeNull();
    cmp.submit();
    expect(sent(update)).toMatchObject({ branchId: MAIN.id });
  });

  it('creates a company-level account by default for a company-wide user', () => {
    const { cmp, create } = setup();
    cmp.form.patchValue({ name: 'Head office cash' });
    cmp.submit();
    expect(sent(create)).toMatchObject({ branchId: null });
  });

  it('creates the account on the working branch by default for a branch-limited user', () => {
    const { cmp, create } = setup({ scope: 'AssignedBranches' });
    cmp.form.patchValue({ name: 'North cash' });
    cmp.submit();
    expect(sent(create)).toMatchObject({ branchId: NORTH.id });
  });
});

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
    cmp.form.patchValue({ name: 'Drawer' });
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
