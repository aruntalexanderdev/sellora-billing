import { DatePipe } from '@angular/common';
import { Component, DestroyRef, HostListener, OnInit, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { AbstractControl, FormArray, FormBuilder, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { map } from 'rxjs';
import { ContextService } from '../../../../core/context/context.service';
import { toProblem } from '../../../../core/http/api-errors';
import type { HasUnsavedChanges } from '../../../../core/unsaved-changes.guard';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import { UiAiAssist } from '../../../../shared/ai/ai-assist/ai-assist';
import { UiButton } from '../../../../shared/ui/button/button';
import { HelpLink } from '../../../../shared/ui/help-link/help-link';
import { HELP_TARGETS } from '../../../manuals/manuals.catalog';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { problemText } from '../../../../shared/scope/problem-text';
import { CashBankService } from '../../../accounts/cash-bank/cash-bank.service';
import type { AccountOption } from '../../../accounts/cash-bank/cash-bank.models';
import type { PrintFormat } from '../../../print/print.models';
import { PrintService } from '../../../print/print.service';
import type { EffectivePrintSettings, PrintSettingsList, PrintSettingsRow } from '../print-settings.models';
import {
  DOC_TYPE_ROWS, MAX_LOGO_BYTES, TEXT_LIMITS, borderLuminance, formValueFromRow, inheritPlaceholder, logoWarnings, requestFromFormValue, validateLogoFile,
  type LogoMeasure, type PrintSettingsFormValue, type TriState,
} from '../print-settings.mapping';
import { PrintSettingsPreview } from '../print-settings-preview/print-settings-preview';
import { PrintSettingsService } from '../print-settings.service';

type ToggleKey = 'showLogo' | 'showBankDetails' | 'showUpiQr' | 'showSignature' | 'showTerms' | 'showHsn' | 'showDiscount' | 'showYouSaved' | 'challanShowValue' | 'showPoweredBy' | 'showMrp' | 'showPriceLevel';
type TextKey = 'headerLines' | 'footerText' | 'termsText' | 'signatureLabel' | 'bankAccountName' | 'bankName' | 'bankAccountNumber' | 'bankIfsc' | 'bankBranchName';
type FieldKey = ToggleKey | TextKey | 'upiFinancialAccountId';

/** A picked logo waiting for confirmation: shown in a header mock-up with advisory warnings before it is uploaded. */
interface PendingLogo {
  file: File;
  url: string;
  warnings: string[];
}

/**
 * Print settings (PD-D4): its own page and permission (`PrintSettings.Manage`, company-only). One form edits either the
 * company defaults or one branch's overrides; every field is Inherit / On / Off (booleans) or blank = inherit (text).
 * The inherited value is shown in every "Default" / "Inherit" option, and the live preview applies the unsaved form to a sample document.
 */
@Component({
  selector: 'app-print-settings-page',
  standalone: true,
  imports: [ReactiveFormsModule, UiButton, HelpLink, DatePipe, PrintSettingsPreview, UiAiAssist],
  providers: [AiAssistTracker],
  templateUrl: './print-settings-page.html',
  styleUrl: './print-settings-page.scss',
})
export class PrintSettingsPage implements OnInit, HasUnsavedChanges {
  private readonly aiTracker = inject(AiAssistTracker);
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
    { key: 'showPoweredBy', label: 'Show "Powered by Sellora"' },
  ];
  readonly columnToggles: { key: ToggleKey; label: string }[] = [
    { key: 'showHsn', label: 'HSN column' },
    { key: 'showMrp', label: 'MRP column (sales invoices)' },
    { key: 'showPriceLevel', label: 'Show price level (sales invoices)' },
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
    showPoweredBy: ['inherit' as TriState],
    showMrp: ['inherit' as TriState],
    showPriceLevel: ['inherit' as TriState],
    documentTypes: this.fb.nonNullable.array(
      DOC_TYPE_ROWS.map((d) => this.fb.nonNullable.group({
        documentType: [d.type as string], defaultFormat: ['' as string], copies: [''],
        // Types without copy labels (shipment, adjustment, expense) keep the toggle disabled at inherit.
        copyLabels: [{ value: 'inherit' as TriState, disabled: !d.hasCopyLabels }],
      })),
    ),
  });

  readonly docTypeGroups = (): FormGroup[] => (this.form.controls.documentTypes as FormArray).controls as FormGroup[];

  /** The whole form (disabled controls included) as a signal: feeds the preview and the override markers. */
  private readonly formValue = toSignal(
    this.form.valueChanges.pipe(map(() => this.form.getRawValue() as PrintSettingsFormValue)),
    { initialValue: this.form.getRawValue() as PrintSettingsFormValue },
  );
  readonly previewSettings = computed(() => requestFromFormValue(this.formValue()));
  /** Bumped after a logo change so the preview picks up the new logo. */
  readonly previewRevision = signal(0);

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
  /** What the level inherits (system defaults for the company, the company for a branch): labels every Default / Inherit option. */
  readonly inherited = signal<EffectivePrintSettings | null>(null);
  readonly logoUrl = signal<string | null>(null);
  readonly logoError = signal<string | null>(null);
  readonly logoBusy = signal(false);
  readonly pendingLogo = signal<PendingLogo | null>(null);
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

  /** Number of fields this level sets itself (branch tab: the overrides). */
  readonly overrideCount = computed(() => {
    const v = this.formValue();
    const fields = (Object.keys(v) as (keyof PrintSettingsFormValue)[]).filter((k) => k !== 'documentTypes' && isSet(v[k] as string));
    const types = v.documentTypes.reduce((n, d) => n + [d.defaultFormat, d.copies].filter((x) => x !== '').length + (d.copyLabels !== 'inherit' ? 1 : 0), 0);
    return fields.length + types;
  });

  /** Default format per type for the preview: the form value, else what the level inherits. */
  readonly defaultFormats = computed<Record<string, PrintFormat>>(() => {
    const inherited = this.inherited();
    const out: Record<string, PrintFormat> = {};
    for (const d of this.formValue().documentTypes) {
      const own = d.defaultFormat as PrintFormat | '';
      const fallback = inherited?.documentTypes.find((t) => t.documentType === d.documentType)?.defaultFormat;
      if (own || fallback) out[d.documentType] = (own || fallback) as PrintFormat;
    }
    return out;
  });

  readonly lastChanged = computed(() => {
    const r = this.row();
    return r?.id && r.updatedAt ? { at: r.updatedAt, by: r.updatedByName ?? null } : null;
  });

  hasUnsavedChanges(): boolean {
    return this.form.dirty;
  }

  /** Closing or reloading the tab with unsaved edits asks the browser to confirm (the route guard covers in-app navigation). */
  @HostListener('window:beforeunload', ['$event'])
  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (!this.hasUnsavedChanges()) return;
    event.preventDefault();
    event.returnValue = ''; // older browsers
  }

  ngOnInit(): void {
    this.destroyRef.onDestroy(() => { this.revokeLogo(); this.clearPendingLogo(); });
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

  /** Puts the stored row of the current level into the form and refreshes the logo, the effective panel and the inherited values. */
  private applyRow(): void {
    const v: PrintSettingsFormValue = formValueFromRow(this.row());
    this.form.reset(v);
    this.aiTracker.reset();
    this.form.markAsPristine();
    this.serverError.set(null);
    this.logoError.set(null);
    this.clearPendingLogo();
    this.loadLogo(this.row()?.logoId ?? null);
    this.loadEffective();
    this.service.inherited(this.branchId()).subscribe({ next: (e) => this.inherited.set(e), error: () => this.inherited.set(null) });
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
    const request = requestFromFormValue(this.form.getRawValue() as PrintSettingsFormValue);
    const aiList = this.aiTracker.fieldsFor(
      { headerLines: request.headerLines, footerText: request.footerText, termsText: request.termsText },
      ['headerLines', 'footerText', 'termsText'],
    );
    this.service.save(this.branchId(), aiList.length ? { ...request, aiAssistedFields: aiList } : request).subscribe({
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

  // ---- Inherited values (item: show what "Default" means) ----

  triLabel(t: TriState, key?: ToggleKey): string {
    if (t !== 'inherit') return t === 'on' ? 'On' : 'Off';
    const value = key ? this.inherited()?.[key] : undefined;
    return typeof value === 'boolean' ? this.withInherited(value ? 'On' : 'Off') : this.inheritLabel();
  }

  formatInheritLabel(type: string): string {
    const f = this.inheritedType(type)?.defaultFormat;
    return f ? this.withInherited(f) : this.inheritLabel();
  }

  copiesInheritLabel(type: string): string {
    const c = this.inheritedType(type)?.copies;
    return c ? this.withInherited(String(c)) : this.inheritLabel();
  }

  copyLabelsInheritLabel(type: string): string {
    const l = this.inheritedType(type)?.copyLabelsEnabled;
    return typeof l === 'boolean' ? this.withInherited(l ? 'On' : 'Off') : this.inheritLabel();
  }

  placeholder(key: TextKey): string {
    return inheritPlaceholder(this.inherited()?.[key] ?? null, this.isBranch(), key === 'signatureLabel' ? 'Authorised Signatory' : undefined);
  }

  upiInheritLabel(): string {
    const id = this.inherited()?.upiFinancialAccountId;
    return id ? this.withInherited(this.accountLabel(id)) : `${this.inheritLabel()} (none)`;
  }

  /** "Default (A4)" on the company tab, "Inherit (company: A4)" on a branch. */
  private withInherited(value: string): string {
    return this.isBranch() ? `Inherit (company: ${value})` : `Default (${value})`;
  }

  private inheritedType(type: string) {
    return this.inherited()?.documentTypes.find((d) => d.documentType === type);
  }

  // ---- Override markers and per-field reset (branch tab) ----

  isOverridden(key: FieldKey): boolean {
    return isSet(this.formValue()[key] as string);
  }

  resetField(key: FieldKey): void {
    const control = this.form.controls[key] as AbstractControl<string>;
    control.setValue(key.startsWith('show') || key === 'challanShowValue' ? 'inherit' : '');
    control.markAsDirty();
    if (key === 'headerLines' || key === 'footerText' || key === 'termsText') this.aiTracker.unmark(key);
  }

  isRowOverridden(index: number): boolean {
    const d = this.formValue().documentTypes[index];
    return !!d && (d.defaultFormat !== '' || d.copies !== '' || d.copyLabels !== 'inherit');
  }

  resetRow(index: number): void {
    const group = this.docTypeGroups()[index];
    group.patchValue({ defaultFormat: '', copies: '', copyLabels: 'inherit' });
    group.markAsDirty();
  }

  // ---- Logo: pick → check in a header mock-up with warnings → confirm upload ----

  onLogoPicked(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    this.logoError.set(null);
    if (!file) return;
    const problem = validateLogoFile(file);
    if (problem) { this.logoError.set(problem); return; }
    this.clearPendingLogo();
    const url = URL.createObjectURL(file);
    this.pendingLogo.set({ file, url, warnings: [] });
    void measureLogo(url).then((m) => {
      const pending = this.pendingLogo();
      if (m && pending?.url === url) this.pendingLogo.set({ ...pending, warnings: logoWarnings(m) });
    });
  }

  confirmLogo(): void {
    const pending = this.pendingLogo();
    if (!pending || this.logoBusy()) return;
    this.logoBusy.set(true);
    this.service.uploadLogo(this.branchId(), pending.file).subscribe({
      next: () => { this.logoBusy.set(false); this.clearPendingLogo(); this.refreshAfterLogo('Logo saved.'); },
      error: (err) => {
        this.logoBusy.set(false);
        const first = Object.values(toProblem(err)?.errors ?? {})[0]?.[0];
        this.logoError.set(first ?? (toProblem(err)?.status === 413 ? 'The logo must be 512 KB or smaller.' : problemText(err, 'Could not upload the logo.')));
      },
    });
  }

  cancelLogo(): void {
    this.clearPendingLogo();
  }

  private clearPendingLogo(): void {
    const pending = this.pendingLogo();
    if (pending) URL.revokeObjectURL(pending.url);
    this.pendingLogo.set(null);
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

  /** The logo is its own call; reload the list, the effective panel and the preview but keep unsaved form edits. */
  private refreshAfterLogo(message: string): void {
    this.service.list().subscribe({
      next: (l) => {
        this.list.set(l);
        this.loadLogo(this.row()?.logoId ?? null);
        this.loadEffective();
        this.previewRevision.update((n) => n + 1);
        this.toast.show(message);
      },
    });
  }

  yesNo(v: boolean): string {
    return v ? 'Yes' : 'No';
  }

  accountLabel(id: string | null): string {
    return id ? this.accounts().find((a) => a.id === id)?.name ?? 'Selected account' : 'None';
  }
}

/** A text field is set when not blank; a tri-state when not Inherit. */
function isSet(value: string | undefined): boolean {
  return value !== undefined && value !== '' && value !== 'inherit';
}

/** Pixel size and border luminance of an image URL; null when it cannot be read (or after 2 s). */
function measureLogo(url: string): Promise<LogoMeasure | null> {
  return new Promise((resolve) => {
    const timer = setTimeout(() => resolve(null), 2000);
    const img = new Image();
    img.onerror = () => { clearTimeout(timer); resolve(null); };
    img.onload = () => {
      clearTimeout(timer);
      let luminance: number | null = null;
      try {
        const size = 48;
        const canvas = document.createElement('canvas');
        canvas.width = size;
        canvas.height = size;
        const ctx = canvas.getContext('2d');
        if (ctx) {
          ctx.drawImage(img, 0, 0, size, size);
          luminance = borderLuminance(ctx.getImageData(0, 0, size, size).data, size, size);
        }
      } catch { luminance = null; }
      resolve({ width: img.naturalWidth, height: img.naturalHeight, borderLuminance: luminance });
    };
    img.src = url;
  });
}
