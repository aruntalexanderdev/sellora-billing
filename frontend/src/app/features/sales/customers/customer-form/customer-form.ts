import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { GSTIN_LENGTH, GSTIN_MESSAGE, gstinValidator, normalizeGstin } from '../../../../shared/tax/gstin';
import { PriceLevelsService, type PriceLevel, type PriceLevelOption } from '../../../../shared/pricing/price-levels';
import { GeoSelect } from '../../../../shared/geo/geo-select';
import type { GeoStoredLink } from '../../../../shared/geo/geo.models';
import { AuthService } from '../../../../core/auth/auth.service';
import { SettingsService } from '../../../masters/settings/settings.service';
import { UiButton } from '../../../../shared/ui/button/button';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { CustomersService } from '../customers.service';
import type { ApiProblem } from '../../../../core/auth/auth.models';
import type { HasUnsavedChanges } from '../../../../core/unsaved-changes.guard';

@Component({
  selector: 'app-customer-form',
  standalone: true,
  imports: [ReactiveFormsModule, RouterLink, UiButton, GeoSelect],
  templateUrl: './customer-form.html',
  styleUrl: '../../../administration/users/user-form/user-form.scss',
})
export class CustomerForm implements OnInit, HasUnsavedChanges {
  readonly gstinLength = GSTIN_LENGTH;
  readonly gstinMessage = GSTIN_MESSAGE;

  private readonly fb = inject(FormBuilder);
  private readonly customersService = inject(CustomersService);
  private readonly toast = inject(ToastService);
  private readonly auth = inject(AuthService);
  private readonly settingsService = inject(SettingsService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly levelsService = inject(PriceLevelsService);

  readonly customerId = this.route.snapshot.paramMap.get('id');
  readonly isEdit = computed(() => this.customerId !== null && this.customerId !== 'new');

  readonly form = this.fb.nonNullable.group({
    name: ['', Validators.required],
    phone: [''],
    address: [''],
    gstin: ['', gstinValidator],
    countryId: [''],
    stateId: [''],
    defaultPriceLevel: ['Retail' as PriceLevel],
  });

  readonly levels = signal<PriceLevelOption[]>(PriceLevelsService.fallback());
  /** R3b-OQ3: the walk-in customer is a shared record and always uses Retail. */
  readonly isWalkIn = signal(false);

  readonly storedCountry = signal<GeoStoredLink | null>(null);
  readonly storedState = signal<GeoStoredLink | null>(null);
  readonly saving = signal(false);
  readonly serverError = signal<string | null>(null);
  private saved = false;

  hasUnsavedChanges(): boolean {
    return !this.saved && this.form.dirty;
  }

  ngOnInit(): void {
    this.defaultCountry();
    this.levelsService.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    if (this.isEdit()) {
      this.customersService.get(this.customerId!).subscribe({
        next: (c) => {
          this.setStored(c);
          this.isWalkIn.set(c.isWalkIn);
          if (c.isWalkIn) this.form.controls.defaultPriceLevel.disable({ emitEvent: false });
          this.form.patchValue({ name: c.name, phone: c.phone ?? '', address: c.address ?? '', gstin: c.gstin ?? '', countryId: c.countryId ?? '', stateId: c.stateId ?? '', defaultPriceLevel: c.isWalkIn ? 'Retail' : (c.defaultPriceLevel ?? 'Retail') });
        },
      });
    }
  }

  private setStored(x: { countryId: string | null; countryName: string | null; stateId: string | null; stateName: string | null }): void {
    this.storedCountry.set(x.countryId ? { id: x.countryId, name: x.countryName ?? '' } : null);
    this.storedState.set(x.stateId ? { id: x.stateId, name: x.stateName ?? '' } : null);
  }

  /** D7/D27: a new record defaults to the Business Settings country (state stays empty); the user can change it. */
  private defaultCountry(): void {
    if (this.isEdit() || !this.auth.hasPermission('Masters.View')) return;
    this.settingsService.get().subscribe({
      next: (s) => {
        if (s.countryId && !this.form.controls.countryId.value) this.form.controls.countryId.setValue(s.countryId);
      },
      error: () => undefined,
    });
  }

  /** Always posts the current links (null clears, D22). */
  private buildRequest() {
    const v = this.form.getRawValue();
    return { ...v, gstin: normalizeGstin(v.gstin), countryId: v.countryId || null, stateId: v.countryId ? v.stateId || null : null, defaultPriceLevel: this.isWalkIn() ? ('Retail' as PriceLevel) : v.defaultPriceLevel };
  }

  submit(): void {
    this.serverError.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    this.saving.set(true);
    const request$ = this.isEdit()
      ? this.customersService.update(this.customerId!, this.buildRequest())
      : this.customersService.create(this.buildRequest());

    request$.subscribe({
      next: () => {
        this.saving.set(false);
        this.saved = true;
        this.toast.show(this.isEdit() ? 'Customer updated.' : 'Customer created.');
        this.router.navigateByUrl('/sales/customers');
      },
      error: (err: HttpErrorResponse) => {
        this.saving.set(false);
        const problem = err.error as ApiProblem | undefined;
        if (problem?.errors) {
          for (const [field, messages] of Object.entries(problem.errors)) {
            this.form.get(field.charAt(0).toLowerCase() + field.slice(1))?.setErrors({ server: messages[0] });
          }
          return;
        }
        this.serverError.set(problem?.title ?? 'Something went wrong.');
      },
    });
  }
}
