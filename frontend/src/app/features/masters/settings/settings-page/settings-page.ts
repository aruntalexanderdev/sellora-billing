import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { GeoSelect } from '../../../../shared/geo/geo-select';
import type { GeoStoredLink } from '../../../../shared/geo/geo.models';
import { UiButton } from '../../../../shared/ui/button/button';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { AuthService } from '../../../../core/auth/auth.service';
import { AiSettingsSection } from '../ai-settings-section/ai-settings-section';
import { PaymentGatewaySection } from '../payment-gateway-section/payment-gateway-section';
import { SettingsService } from '../settings.service';
import { CurrenciesService } from '../../../administration/currencies/currencies.service';
import type { CurrencyItem } from '../../../administration/currencies/currencies.models';
import type { ApiProblem } from '../../../../core/auth/auth.models';
import type { GstRegistrationType, ReceiptPostingMode, UpdateBusinessSettingsRequest } from '../settings.models';
import type { HasUnsavedChanges } from '../../../../core/unsaved-changes.guard';
import { AUTOMATIC_TIME_ZONE, automaticTimeZoneLabel, timeZoneOptions } from '../../../../shared/dates/time-zones';

export const DEFAULT_NOTIFICATION_RETENTION_DAYS = 90;

/** Whole numbers only (NT-D49); empty is handled by `required`. */
function integerValidator(c: AbstractControl): ValidationErrors | null {
  const v = c.value;
  return v === null || v === '' || Number.isInteger(Number(v)) ? null : { integer: true };
}

@Component({
  selector: 'app-settings-page',
  standalone: true,
  imports: [ReactiveFormsModule, UiButton, GeoSelect, AiSettingsSection, PaymentGatewaySection],
  templateUrl: './settings-page.html',
  styleUrl: '../../../administration/users/user-form/user-form.scss',
})
export class SettingsPage implements OnInit, HasUnsavedChanges {
  private readonly fb = inject(FormBuilder);
  private readonly settingsService = inject(SettingsService);
  private readonly currenciesService = inject(CurrenciesService);
  private readonly toast = inject(ToastService);
  private readonly auth = inject(AuthService);

  readonly canEdit = computed(() => this.auth.hasPermission('Masters.Edit'));

  readonly form = this.fb.nonNullable.group({
    businessName: ['', Validators.required],
    addressLine: [''],
    city: [''],
    countryId: [''],
    stateId: [''],
    gstin: [''],
    gstRegistrationType: ['Regular' as GstRegistrationType],
    timeZoneId: [AUTOMATIC_TIME_ZONE],
    phone: [''],
    email: ['', Validators.email],
    invoicePrefix: ['', Validators.required],
    baseCurrencyId: ['', Validators.required],
    receiptPostingMode: ['Direct' as ReceiptPostingMode],
    receiptSeparationOfDuties: [false],
    sellingPricesIncludeTax: [true],
    blockSalesAboveMrp: [false],
    maxBillDiscountPercent: [null as number | null, [Validators.min(0), Validators.max(100)]],
    hsnRequiredFrom: [''],
    transferApprovalSeparationOfDuties: [true],
    transferRequesterApprovalThreshold: [null as number | null, [Validators.min(0)]],
    notificationRetentionDays: [DEFAULT_NOTIFICATION_RETENTION_DAYS as number | null, [Validators.required, Validators.min(7), Validators.max(365), integerValidator]],
  });

  /** #80: the stored zone (kept selectable if outside the list) and the zone in effect, for the automatic label. */
  readonly storedTimeZone = signal<string | null>(null);
  readonly effectiveTimeZone = signal<string | null>(null);
  readonly timeZones = computed(() => timeZoneOptions(this.storedTimeZone()));
  readonly automaticTimeZoneLabel = computed(() => automaticTimeZoneLabel(this.effectiveTimeZone()));
  readonly automaticTimeZone = AUTOMATIC_TIME_ZONE;

  /** Products without HSN (read-only, from the server); null = unknown. */
  readonly productsWithoutHsnCount = signal<number | null>(null);
  /** The saved date was cleared in this session and not yet saved. */
  readonly hsnCleared = signal(false);
  /** Warn when a date is set (or being set) and products still lack an HSN. */
  readonly showHsnWarning = computed(() => (this.productsWithoutHsnCount() ?? 0) > 0 && (!!this.hsnDate() && !this.hsnCleared()));
  private readonly hsnDate = signal('');

  readonly registrationTypes: { value: GstRegistrationType; label: string }[] = [
    { value: 'Regular', label: 'Regular (issues Tax Invoices)' },
    { value: 'Composition', label: 'Composition (issues Bills of Supply)' },
  ];

  readonly postingModes: { value: ReceiptPostingMode; label: string }[] = [
    { value: 'Direct', label: 'Direct (the receiver posts)' },
    { value: 'SupervisorApproval', label: 'Supervisor approval (a supervisor approves, which posts)' },
  ];

  readonly currencies = signal<CurrencyItem[]>([]);
  readonly storedCountry = signal<GeoStoredLink | null>(null);
  readonly storedState = signal<GeoStoredLink | null>(null);
  readonly legacyState = signal<string | null>(null);

  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly serverError = signal<string | null>(null);
  private saved = false;

  hasUnsavedChanges(): boolean {
    return !this.saved && this.form.dirty;
  }

  ngOnInit(): void {
    // Only active currencies can be chosen; the current base stays listed even if it were ever inactive.
    this.currenciesService.list().subscribe({ next: (list) => this.currencies.set(list) });

    this.settingsService.get().subscribe({
      next: (s) => {
        this.form.patchValue({
          businessName: s.businessName,
          addressLine: s.addressLine ?? '',
          city: s.city ?? '',
          countryId: s.countryId ?? '',
          stateId: s.stateId ?? '',
          gstin: s.gstin ?? '',
          gstRegistrationType: s.gstRegistrationType ?? 'Regular',
          timeZoneId: s.timeZoneId ?? AUTOMATIC_TIME_ZONE,
          phone: s.phone ?? '',
          email: s.email ?? '',
          invoicePrefix: s.invoicePrefix,
          baseCurrencyId: s.baseCurrencyId,
          receiptPostingMode: s.receiptPostingMode ?? 'Direct',
          receiptSeparationOfDuties: s.receiptSeparationOfDuties ?? false,
          sellingPricesIncludeTax: s.sellingPricesIncludeTax ?? true,
          blockSalesAboveMrp: s.blockSalesAboveMrp ?? false,
          maxBillDiscountPercent: s.maxBillDiscountPercent ?? null,
          hsnRequiredFrom: s.hsnRequiredFrom ?? '',
          transferApprovalSeparationOfDuties: s.transferApprovalSeparationOfDuties ?? true,
          transferRequesterApprovalThreshold: s.transferRequesterApprovalThreshold ?? null,
          notificationRetentionDays: s.notificationRetentionDays ?? DEFAULT_NOTIFICATION_RETENTION_DAYS,
        });
        this.hsnDate.set(s.hsnRequiredFrom ?? '');
        this.storedTimeZone.set(s.timeZoneId ?? null);
        this.effectiveTimeZone.set(s.effectiveTimeZoneId ?? null);
        this.productsWithoutHsnCount.set(s.productsWithoutHsnCount ?? null);
        this.storedCountry.set(s.countryId ? { id: s.countryId, name: s.countryName ?? '' } : null);
        this.storedState.set(s.stateId ? { id: s.stateId, name: s.stateName ?? '' } : null);
        this.legacyState.set(s.stateId ? null : s.state);
        if (!this.canEdit()) this.form.disable();
        this.loading.set(false);
      },
    });
  }

  /** Always posts the current links (null clears, D22) and the discount cap; the legacy free-text state is never written (D6). */
  buildRequest() {
    const v = this.form.getRawValue();
    // maxBillDiscountPercent is always posted: empty clears the cap (T15).
    const { hsnRequiredFrom, transferRequesterApprovalThreshold, notificationRetentionDays, ...rest } = v;
    const request: UpdateBusinessSettingsRequest = { ...rest, countryId: v.countryId || null, stateId: v.countryId ? v.stateId || null : null, maxBillDiscountPercent: v.maxBillDiscountPercent ?? null, notificationRetentionDays: Number(notificationRetentionDays) };
    // T34: omitted = unchanged; a cleared date is sent as clearHsnRequiredFrom.
    if (hsnRequiredFrom) request.hsnRequiredFrom = hsnRequiredFrom;
    else if (this.hsnCleared()) request.clearHsnRequiredFrom = true;
    // FI-D48: omitted = unchanged; an emptied threshold turns two-level approval off.
    if (transferRequesterApprovalThreshold != null && `${transferRequesterApprovalThreshold}` !== '') request.transferRequesterApprovalThreshold = Number(transferRequesterApprovalThreshold);
    else request.clearTransferRequesterApprovalThreshold = true;
    return request;
  }

  onHsnDateInput(): void {
    this.hsnCleared.set(false);
    this.hsnDate.set(this.form.controls.hsnRequiredFrom.value);
  }

  clearHsnDate(): void {
    this.form.controls.hsnRequiredFrom.setValue('');
    this.form.controls.hsnRequiredFrom.markAsDirty();
    this.hsnCleared.set(true);
    this.hsnDate.set('');
  }

  submit(): void {
    this.serverError.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    this.saving.set(true);
    this.settingsService.update(this.buildRequest()).subscribe({
      next: (saved) => {
        this.saving.set(false);
        this.saved = true;
        this.hsnCleared.set(false);
        if (saved) {
          this.productsWithoutHsnCount.set(saved.productsWithoutHsnCount ?? this.productsWithoutHsnCount());
          if ('hsnRequiredFrom' in saved) this.form.controls.hsnRequiredFrom.setValue(saved.hsnRequiredFrom ?? '');
          this.storedTimeZone.set(saved.timeZoneId ?? null);
          this.effectiveTimeZone.set(saved.effectiveTimeZoneId ?? null);
        }
        this.form.markAsPristine();
        this.toast.show('Business settings saved.');
      },
      error: (err: HttpErrorResponse) => {
        this.saving.set(false);
        const problem = err.error as ApiProblem | undefined;
        if (problem?.errors) {
          let matched = false;
          for (const [field, messages] of Object.entries(problem.errors)) {
            const control = this.form.get(field.charAt(0).toLowerCase() + field.slice(1));
            if (control) {
              control.setErrors({ server: messages[0] });
              matched = true;
            }
          }
          if (matched) return;
        }
        this.serverError.set(problem?.title ?? 'Something went wrong.');
      },
    });
  }
}
