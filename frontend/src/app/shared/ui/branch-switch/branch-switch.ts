import { Component, computed, input, model } from '@angular/core';
import { BranchSection, sectionLabel } from '../../scope/branch-scope';

/**
 * R1b: branch chips above a per-branch report (Company view of a user limited to some branches). The page shows the selected branch's
 * figures; there is no combined money total. A paged report's chip also shows that branch's entry count (owner decision O8: the
 * combined count stays on the page, the per-branch count sits on the chip). Renders nothing when `branches` is empty.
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
            @let n = count(b);
            @if (n !== null) {
              <span class="count" [attr.aria-label]="n + (n === 1 ? ' entry' : ' entries')">· {{ n }}</span>
            }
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
    .count { color: var(--color-text-muted); margin-left: 4px; }
    .chip.active .count { color: inherit; }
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

  /** The branch's entry count for paged reports (`report.total`); null for summary reports, which have no row count. */
  count(b: BranchSection<unknown>): number | null {
    const total = (b.report as { total?: unknown } | null)?.total;
    return typeof total === 'number' ? total : null;
  }
}
