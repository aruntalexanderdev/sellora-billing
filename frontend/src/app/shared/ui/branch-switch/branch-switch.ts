import { Component, computed, input, model } from '@angular/core';
import { BranchSection, sectionLabel } from '../../scope/branch-scope';

/**
 * R1b: branch chips above a per-branch report (Company view of a user limited to some branches). The page shows the selected branch's
 * figures; there is no combined total. Renders nothing when `branches` is empty.
 */
@Component({
  selector: 'ui-branch-switch',
  standalone: true,
  template: `
    @if (branches().length) {
      <div class="branch-switch no-print" role="group" aria-label="Branch">
        @for (b of branches(); track b.branchId) {
          <button type="button" class="chip" [class.active]="b.branchId === current()" [attr.aria-pressed]="b.branchId === current()" (click)="selected.set(b.branchId)">
            {{ label(b) }}
          </button>
        }
        <span class="hint">Figures are shown per branch; there is no combined total for your branches.</span>
      </div>
    }
  `,
  styles: `
    .branch-switch { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin: 8px 0 12px; }
    .chip { border: 1px solid var(--color-border); background: var(--color-surface); border-radius: 999px; padding: 4px 12px; cursor: pointer; font: inherit; }
    .chip.active { background: var(--color-accent-soft-bg); border-color: var(--color-accent-border); color: var(--color-accent-soft-fg); }
    .hint { color: var(--color-text-muted); font-size: 0.85em; }
  `,
})
export class UiBranchSwitch {
  readonly branches = input<BranchSection<unknown>[]>([]);
  /** Selected branch id (two-way); null = the first branch. */
  readonly selected = model<string | null>(null);
  readonly current = computed(() => {
    const id = this.selected();
    const all = this.branches();
    return all.some((b) => b.branchId === id) ? id : (all[0]?.branchId ?? null);
  });
  readonly label = sectionLabel;
}
