import { Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { problemMessage, toProblem } from '../../../../core/http/api-errors';
import { QuantityPipe } from '../../../../shared/units/quantity.pipe';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import type { ProductBranchSetting } from '../products.models';
import { ProductsService } from '../products.service';

export type ReorderKind = 'branch' | 'inherit' | 'none';

/**
 * R3b-DQ8: blank means "use the product level", 0 means "no alert". Describes what a branch row does so the
 * panel can show the difference clearly.
 */
export function reorderKind(setting: Pick<ProductBranchSetting, 'reorderLevel' | 'effectiveReorderLevel'>): ReorderKind {
  if (setting.reorderLevel === null) return 'inherit';
  return setting.reorderLevel === 0 ? 'none' : 'branch';
}

/** Parses the input text: blank = null (inherit); otherwise a number >= 0 with at most 3 decimals, else undefined (invalid). */
export function parseReorderInput(raw: string): number | null | undefined {
  const text = raw.trim();
  if (text === '') return null;
  const n = Number(text);
  if (!Number.isFinite(n) || n < 0) return undefined;
  if (Math.abs(Math.round(n * 1000) - n * 1000) > 1e-6) return undefined;
  return n;
}

/** R3b: reorder level per accessible branch of a product (edit gated per branch by the server's `canEdit`). */
@Component({
  selector: 'app-product-branch-settings',
  standalone: true,
  imports: [QuantityPipe],
  templateUrl: './product-branch-settings.html',
  styleUrl: './product-branch-settings.scss',
})
export class ProductBranchSettings implements OnInit {
  private readonly products = inject(ProductsService);
  private readonly toast = inject(ToastService);

  readonly productId = input.required<string>();
  readonly baseUnitLabel = input<string>('');
  readonly decimalPlaces = input<number>(3);

  readonly rows = signal<ProductBranchSetting[]>([]);
  readonly loading = signal(true);
  readonly savingId = signal<string | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly hasRows = computed(() => this.rows().length > 0);
  readonly kind = reorderKind;

  ngOnInit(): void {
    this.products.getBranchSettings(this.productId()).subscribe({
      next: (rows) => {
        this.rows.set(rows);
        this.loading.set(false);
      },
      error: () => this.loading.set(false),
    });
  }

  save(row: ProductBranchSetting, event: Event): void {
    const input = event.target as HTMLInputElement;
    const value = parseReorderInput(input.value);
    if (value === undefined) {
      this.setError(row.branchId, 'Enter 0 or more with at most 3 decimal places, or leave blank to use the product level.');
      return;
    }
    if (value === row.reorderLevel) {
      this.setError(row.branchId, null);
      return;
    }
    this.setError(row.branchId, null);
    this.savingId.set(row.branchId);
    this.products.setBranchSetting(this.productId(), row.branchId, value).subscribe({
      next: () => {
        this.savingId.set(null);
        this.toast.show(`${row.branchName}: ${value === null ? 'reorder level cleared, the product level applies.' : value === 0 ? 'reorder alert switched off.' : 'reorder level saved.'}`);
        this.reload();
      },
      error: (err) => {
        this.savingId.set(null);
        const problem = toProblem(err);
        const field = problem?.errors?.['reorderLevel'] ?? problem?.errors?.['ReorderLevel'];
        this.setError(row.branchId, field?.[0] ?? problemMessage(problem, 'Could not save this reorder level.'));
        input.value = row.reorderLevel?.toString() ?? '';
      },
    });
  }

  private reload(): void {
    this.products.getBranchSettings(this.productId()).subscribe({ next: (rows) => this.rows.set(rows) });
  }

  private setError(branchId: string, message: string | null): void {
    this.errors.update((e) => {
      const next = { ...e };
      if (message) next[branchId] = message;
      else delete next[branchId];
      return next;
    });
  }
}
