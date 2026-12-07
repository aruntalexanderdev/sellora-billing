import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { FormArray, FormBuilder, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { ContextService } from '../../../../core/context/context.service';
import { toProblem } from '../../../../core/http/api-errors';
import type { HasUnsavedChanges } from '../../../../core/unsaved-changes.guard';
import { UiButton } from '../../../../shared/ui/button/button';
import { HelpLink } from '../../../../shared/ui/help-link/help-link';
import { HELP_TARGETS } from '../../../manuals/manuals.catalog';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { problemText } from '../../../../shared/scope/problem-text';
import { CashBankService } from '../../../accounts/cash-bank/cash-bank.service';
import type { AccountOption } from '../../../accounts/cash-bank/cash-bank.models';
import { PrintService } from '../../../print/print.service';
import type { EffectivePrintSettings, PrintSettingsList, PrintSettingsRow } from '../print-settings.models';
import {
  DOC_TYPE_ROWS, MAX_LOGO_BYTES, TEXT_LIMITS, formValueFromRow, requestFromFormValue, validateLogoFile, type PrintSettingsFormValue, type TriState,
} from '../print-settings.mapping';
import { PrintSettingsService } from '../print-settings.service';

type ToggleKey = 'showLogo' | 'showBankDetails' | 'showUpiQr' | 'showSignature' | 'showTerms' | 'showHsn' | 'showDiscount' | 'showYouSaved' | 'challanShowValue';

/**
 * Print settings (PD-D4): its own page and permission (`PrintSettings.Manage`, company-only). One form edits either the
 * company defaults or one branch's overrides; every field is Inherit / On / Off (booleans) or blank = inherit (text).
 */
@Component({
  selector: 'app-print-settings-page',
  standalone: true,
  imports: [ReactiveFormsModule, UiButton, HelpLink],
  templateUrl: './print-settings-page.html',
  styleUrl: './print-settings-page.scss',
})
export class PrintSettingsPage implements OnInit, HasUnsavedChanges {
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(PrintSettingsService);
  private readonly printService = inject(PrintService);
  private readonly cashBank = inject(CashBankService);
  private readonly context = inject(ContextService);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmDialogService);
  private readonly destroyRef = inject(DestroyRef);

  readonly limits = TEXT_LIMITS;
  readonly help = HELP_TARGETS.printSettings;
  readonly docTypeRows = DOC_TYPE_ROWS;
  readonly maxLogoKb = MAX_LOGO_BYTES / 1024;
  readonly copyOptions = ['1', '2', '3'];
  readonly triStates: TriState[] = ['inherit', 'on', 'off'];
  readonly generalToggles: { key: ToggleKey; label: string }[] = [
    { key: 'showLogo', label: 'Show logo' },
    { key: 'showBankDetails', label: 'Show bank details' },
    { key: 'showUpiQr', label: 'Show UPI QR' },
    { key: 'showSignature', label: 'Show signature box' },
    { key: 'showTerms', label: 'Show terms' },
  ];
  // No MRP toggle: the product has no MRP field (OP-005).
  readonly columnToggles: { key: ToggleKey; label: string }[] = [
    { key: 'showHsn', label: 'HSN column' },
    { key: 'showDiscount', label: 'Discount column' },
    { key: 'showYouSaved', label: 'You saved' },
  ];

  readonly form = this.fb.nonNullable.group({
    headerLines: ['', Validators.maxLength(TEXT_LIMITS.headerLines)],
    footerText: ['', Validators.maxLength(TEXT_LIMITS.footerText)],
    termsText: ['', Validators.maxLength(TEXT_LIMITS.termsText)],
    signatureLabel: ['', Validators.maxLength(TEXT_LIMITS.signatureLabel)],
    bankAccountName: ['', Validators.maxLength(TEXT_LIMITS.bankAccountName)],
    bankName: ['', Validators.maxLength(TEXT_LIMITS.bankName)],
    bankAccountNumber: ['', Validators.maxLength(TEXT_LIMITS.bankAccountNumber)],
    bankIfsc: ['', Validators.maxLength(TEXT_LIMITS.bankIfsc)],
    bankBranchName: ['', Validators.maxLength(TEXT_LIMITS.bankBranchName)],
    upiFinancialAccountId: [''],
    showLogo: ['inherit' as TriState],
    showBankDetails: ['inherit' as TriState],
    showUpiQr: ['inherit' as TriState],
    showHsn: ['inherit' as TriState],
    showDiscount: ['inherit' as TriState],
    showYouSaved: ['inherit' as TriState],
    showSignature: ['inherit' as TriState],
    showTerms: ['inherit' as TriState],
    challanShowValue: ['inherit' as TriState],
    documentTypes: this.fb.nonNullable.array(
      DOC_TYPE_ROWS.map((d) => this.fb.nonNullable.group({ documentType: [d.type as string], defaultFormat: ['' as string], copies: [''], copyLabels: ['inherit' as TriState] })),
    ),
  });

  readonly docTypeGroups = (): FormGroup[] => (this.form.controls.documentTypes as FormArray).controls as FormGroup[];

  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly serverError = signal<string | null>(null);
  readonly list = signal<PrintSettingsList | null>(null);
  /** null = the company level; otherwise the branch whose overrides are edited. */
  readonly branchId = signal<string | null>(null);
  readonly tab = signal<'company' | 'branch'>('company');
  readonly branches = computed(() => this.context.allowedBranches());
  readonly accounts = signal<AccountOption[]>([]);
  /** Bank accounts holding a VPA: the only ones a UPI QR can use (PD-D25). */
  readonly upiAccounts = computed(() => this.accounts().filter((a) => a.hasUpiVpa === true));
  readonly effective = signal<EffectivePrintSettings | null>(null);
  readonly logoUrl = signal<string | null>(null);
  readonly logoError = signal<string | null>(null);
  readonly logoBusy = signal(false);
  private objectUrl: string | null = null;

  /** The stored row of the level being edited (a level without a row = null). */
  readonly row = computed<PrintSettingsRow | null>(() => {
    const l = this.list();
    if (!l) return null;
    const id = this.branchId();
    return id ? l.branches.find((b) => b.branchId === id) ?? null : l.company.id ? l.company : null;
  });
  readonly hasLogo = computed(() => !!this.row()?.logoId);
  readonly isBranch = computed(() => this.branchId() !== null);
  readonly canResetBranch = computed(() => this.isBranch() && !!this.row()?.id);
  readonly inheritLabel = computed(() => (this.isBranch() ? 'Inherit (company)' : 'Default'));

  hasUnsavedChanges(): boolean {
    return this.form.dirty;
  }

  ngOnInit(): void {
    this.destroyRef.onDestroy(() => this.revokeLogo());
    this.cashBank.options().subscribe({ next: (o) => this.accounts.set(o), error: () => undefined });
    this.reload();
  }

  private reload(after?: () => void): void {
    this.service.list().subscribe({
      next: (l) => {
        this.list.set(l);
        this.loading.set(false);
        this.applyRow();
        after?.();
      },
      error: (err) => {
        this.loading.set(false);
        this.serverError.set(problemText(err, 'Could not load print settings.'));
      },
    });
  }

  /** Puts the stored row of the current level into the form and refreshes the logo and the effective panel. */
  private applyRow(): void {
    const v: PrintSettingsFormValue = formValueFromRow(this.row());
    this.form.reset(v);
    this.form.markAsPristine();
    this.serverError.set(null);
    this.logoError.set(null);
    this.loadLogo(this.row()?.logoId ?? null);
    this.loadEffective();
  }

  private loadEffective(): void {
    this.service.effective(this.branchId()).subscribe({ next: (e) => this.effective.set(e), error: () => this.effective.set(null) });
  }

  private loadLogo(logoId: string | null): void {
    this.revokeLogo();
    if (!logoId) return;
    this.printService.logo(logoId).subscribe({
      next: (blob) => { this.objectUrl = URL.createObjectURL(blob); this.logoUrl.set(this.objectUrl); },
      error: () => undefined,
    });
  }

  private revokeLogo(): void {
    if (this.objectUrl) URL.revokeObjectURL(this.objectUrl);
    this.objectUrl = null;
    this.logoUrl.set(null);
  }

  /** Switching level with unsaved edits asks first. */
  async selectTab(tab: 'company' | 'branch'): Promise<void> {
    if (tab === this.tab()) return;
    if (!(await this.discardOk())) return;
    this.tab.set(tab);
    this.branchId.set(tab === 'company' ? null : this.branches()[0]?.id ?? null);
    this.applyRow();
  }

  async selectBranch(id: string): Promise<void> {
    if (id === this.branchId()) return;
    if (!(await this.discardOk())) return;
    this.branchId.set(id || null);
    this.applyRow();
  }

  private async discardOk(): Promise<boolean> {
    return !this.form.dirty || this.confirm.ask({ title: 'Discard changes?', body: 'You have unsaved print settings. Switching discards them.', confirmLabel: 'Discard', destructive: true });
  }

  /** Branch tab without a chosen branch cannot save. */
  readonly canSave = computed(() => this.tab() === 'company' || this.branchId() !== null);

  submit(): void {
    this.serverError.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    if (!this.canSave() || this.saving()) return;
    this.saving.set(true);
    this.service.save(this.branchId(), requestFromFormValue(this.form.getRawValue() as PrintSettingsFormValue)).subscribe({
      next: () => {
        this.saving.set(false);
        this.reload(() => this.toast.show(this.isBranch() ? 'Branch print overrides saved.' : 'Company print settings saved.'));
      },
      error: (err) => {
        this.saving.set(false);
        this.mapServerError(err);
      },
    });
  }

  /** Field errors go onto their control; anything else (document types, copies) shows in the banner. */
  private mapServerError(err: unknown): void {
    const problem = toProblem(err);
    const rest: string[] = [];
    for (const [field, messages] of Object.entries(problem?.errors ?? {})) {
      const control = this.form.get(field.charAt(0).toLowerCase() + field.slice(1));
      if (control && !(control instanceof FormArray)) control.setErrors({ server: messages[0] });
      else rest.push(messages[0]);
    }
    if (rest.length > 0) this.serverError.set(rest.join(' '));
    else if (!Object.keys(problem?.errors ?? {}).length) this.serverError.set(problemText(err, 'Could not save the print settings.'));
  }

  /** Branch DELETE = reset every override to inherit. */
  async resetBranch(): Promise<void> {
    const id = this.branchId();
    if (!id || !this.canResetBranch()) return;
    const ok = await this.confirm.ask({ title: 'Reset branch overrides?', body: 'Every setting of this branch goes back to inheriting the company settings.', confirmLabel: 'Reset to inherit', destructive: true });
    if (!ok) return;
    this.service.resetBranch(id).subscribe({
      next: () => this.reload(() => this.toast.show('Branch now inherits the company print settings.')),
      error: (err) => this.serverError.set(problemText(err, 'Could not reset this branch.')),
    });
  }

  onLogoPicked(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    this.logoError.set(null);
    if (!file) return;
    const problem = validateLogoFile(file);
    if (problem) { this.logoError.set(problem); return; }
    this.logoBusy.set(true);
    this.service.uploadLogo(this.branchId(), file).subscribe({
      next: () => { this.logoBusy.set(false); this.refreshAfterLogo('Logo saved.'); },
      error: (err) => {
        this.logoBusy.set(false);
        const first = Object.values(toProblem(err)?.errors ?? {})[0]?.[0];
        this.logoError.set(first ?? (toProblem(err)?.status === 413 ? 'The logo must be 512 KB or smaller.' : problemText(err, 'Could not upload the logo.')));
      },
    });
  }

  async removeLogo(): Promise<void> {
    if (!this.hasLogo()) return;
    const ok = await this.confirm.ask({ title: 'Remove the logo?', body: 'Documents print without a logo at this level (a company logo is still inherited by branches).', confirmLabel: 'Remove', destructive: true });
    if (!ok) return;
    this.logoBusy.set(true);
    this.service.deleteLogo(this.branchId()).subscribe({
      next: () => { this.logoBusy.set(false); this.refreshAfterLogo('Logo removed.'); },
      error: (err) => { this.logoBusy.set(false); this.logoError.set(problemText(err, 'Could not remove the logo.')); },
    });
  }

  /** The logo is its own call; reload the list and the effective panel but keep unsaved form edits. */
  private refreshAfterLogo(message: string): void {
    this.service.list().subscribe({
      next: (l) => {
        this.list.set(l);
        this.loadLogo(this.row()?.logoId ?? null);
        this.loadEffective();
        this.toast.show(message);
      },
    });
  }

  triLabel(t: TriState): string {
    return t === 'inherit' ? this.inheritLabel() : t === 'on' ? 'On' : 'Off';
  }

  yesNo(v: boolean): string {
    return v ? 'Yes' : 'No';
  }

  accountLabel(id: string | null): string {
    return id ? this.accounts().find((a) => a.id === id)?.name ?? 'Selected account' : 'None';
  }
}
