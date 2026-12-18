import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { AuthService } from '../../../core/auth/auth.service';
import { applyProblem, problemMessage, toProblem } from '../../../core/http/api-errors';
import { LoadError } from '../../../shared/scope/load-error';
import { UiBadge } from '../../../shared/ui/badge/badge';
import { UiButton } from '../../../shared/ui/button/button';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { PurchaseChargeTypesService } from '../purchase-charge-types.service';
import type { PurchaseChargeType } from '../purchase-charges.models';

/** The system type `Other` is fixed: it cannot be renamed or deactivated (R3c-DQ10). */
export const isFixedChargeType = (t: Pick<PurchaseChargeType, 'code' | 'isSystem'>): boolean => t.code === 'Other' || t.isSystem;

/** R3c: purchase charge types master. View needs Purchase.View; create, rename and activate need Masters.Edit. */
@Component({
  selector: 'app-charge-types',
  standalone: true,
  imports: [ReactiveFormsModule, UiBadge, UiButton, LoadError],
  templateUrl: './charge-types.html',
  styleUrl: '../../inventory/margin-tools/margin-tools.scss',
})
export class ChargeTypes implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(PurchaseChargeTypesService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(ToastService);

  readonly fixed = isFixedChargeType;
  readonly types = signal<PurchaseChargeType[]>([]);
  readonly loading = signal(true);
  readonly loadError = signal<string | null>(null);
  readonly saving = signal(false);
  readonly serverError = signal<string | null>(null);
  /** null = form closed; '' = creating; else the id being edited. */
  readonly editingId = signal<string | null>(null);
  readonly canEdit = computed(() => this.auth.hasPermission('Masters.Edit'));

  readonly form = this.fb.nonNullable.group({
    code: ['', [Validators.required, Validators.maxLength(32)]],
    name: ['', [Validators.required, Validators.maxLength(60)]],
    sortOrder: [0, [Validators.required, Validators.min(0)]],
    isActive: [true],
  });

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.loadError.set(null);
    this.service.list(true).subscribe({
      next: (t) => {
        this.types.set(t);
        this.loading.set(false);
      },
      error: (err) => {
        this.loadError.set(problemMessage(toProblem(err), 'Could not load the charge types.'));
        this.loading.set(false);
      },
    });
  }

  startAdd(): void {
    this.serverError.set(null);
    this.editingId.set('');
    this.form.reset({ code: '', name: '', sortOrder: (this.types().reduce((m, t) => Math.max(m, t.sortOrder), 0)) + 1, isActive: true });
    this.form.controls.code.enable();
  }

  startEdit(t: PurchaseChargeType): void {
    this.serverError.set(null);
    this.editingId.set(t.id);
    this.form.reset({ code: t.code, name: t.name, sortOrder: t.sortOrder, isActive: t.isActive });
    // The code is the type's identity; only the name, order and status change.
    this.form.controls.code.disable();
  }

  cancel(): void {
    this.editingId.set(null);
  }

  toggle(t: PurchaseChargeType): void {
    if (isFixedChargeType(t) || !this.canEdit()) return;
    this.service.update(t.id, { code: t.code, name: t.name, sortOrder: t.sortOrder, isActive: !t.isActive }).subscribe({
      next: () => {
        this.toast.show(`${t.name} ${t.isActive ? 'deactivated' : 'activated'}.`);
        this.load();
      },
      error: (err) => this.toast.error(problemMessage(toProblem(err), 'Could not update this charge type.')),
    });
  }

  submit(): void {
    if (this.saving() || !this.canEdit()) return;
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const id = this.editingId();
    const request = { code: v.code.trim(), name: v.name.trim(), sortOrder: Number(v.sortOrder), isActive: v.isActive };
    this.saving.set(true);
    this.serverError.set(null);
    (id ? this.service.update(id, request) : this.service.create(request)).subscribe({
      next: () => {
        this.saving.set(false);
        this.toast.show(id ? 'Charge type updated.' : 'Charge type added.');
        this.editingId.set(null);
        this.load();
      },
      error: (err) => {
        this.saving.set(false);
        this.serverError.set(applyProblem(this.form, toProblem(err)));
      },
    });
  }
}
