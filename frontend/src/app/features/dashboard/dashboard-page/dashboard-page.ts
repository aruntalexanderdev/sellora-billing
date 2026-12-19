import { CdkDrag, CdkDropList, moveItemInArray, type CdkDragDrop } from '@angular/cdk/drag-drop';
import { NgComponentOutlet } from '@angular/common';
import { Component, ElementRef, Injector, OnDestroy, OnInit, afterNextRender, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { AuthService } from '../../../core/auth/auth.service';
import { ContextService } from '../../../core/context/context.service';
import { problemMessage, toProblem } from '../../../core/http/api-errors';
import type { HasUnsavedChanges } from '../../../core/unsaved-changes.guard';
import { UiButton } from '../../../shared/ui/button/button';
import { UiCompanyViewToggle } from '../../../shared/ui/company-view-toggle/company-view-toggle';
import { ConfirmDialogService } from '../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import {
  WIDGET_SIZE_LABEL,
  type DashboardLayout,
  type DashboardWidgetDefinition,
  type DashboardWidgetPlacement,
  type WidgetSize,
} from '../dashboard.models';
import { DashboardService } from '../dashboard.service';
import { WidgetCataloguePicker } from '../edit/catalogue-picker';
import { LiveRegion } from '../edit/live-region';
import { WidgetEditBar } from '../edit/widget-edit-bar';
import { WIDGET_COMPONENTS, isKnownWidget } from '../widgets/widget-registry';

type MoveAction = 'up' | 'down';

/** Index of the rect containing the point, or -1. Exported for tests. */
export function dropTargetIndex(rects: ReadonlyArray<{ left: number; right: number; top: number; bottom: number }>, point: { x: number; y: number }): number {
  return rects.findIndex((r) => point.x >= r.left && point.x <= r.right && point.y >= r.top && point.y <= r.bottom);
}

/** R4: fixed area (title, quick actions, Refresh, Company view) plus the user's widget area with edit mode. */
@Component({
  selector: 'app-dashboard-page',
  standalone: true,
  imports: [
    UiCompanyViewToggle, UiButton, NgComponentOutlet, CdkDropList, CdkDrag,
    WidgetEditBar, WidgetCataloguePicker, LiveRegion,
  ],
  templateUrl: './dashboard-page.html',
  styleUrl: './dashboard-page.scss',
})
export class DashboardPage implements OnInit, OnDestroy, HasUnsavedChanges {
  private readonly service = inject(DashboardService);
  private readonly auth = inject(AuthService);
  private readonly context = inject(ContextService);
  private readonly router = inject(Router);
  private readonly confirm = inject(ConfirmDialogService);
  private readonly toast = inject(ToastService);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly startVersion = this.context.contextVersion();

  readonly components = WIDGET_COMPONENTS;

  readonly loading = signal(true);
  readonly loadError = signal(false);
  /** The last layout from the server (known widgets only). */
  readonly saved = signal<DashboardLayout | null>(null);
  readonly editing = signal(false);
  readonly draft = signal<DashboardWidgetPlacement[]>([]);
  readonly showCatalogue = signal(false);
  readonly saving = signal(false);
  readonly saveError = signal<string | null>(null);
  readonly announcement = signal('');
  /** Bumped by Refresh and the Company view toggle; every placed widget reloads when it changes. */
  readonly refreshTick = signal(0);

  readonly canCreateSale = computed(() => this.auth.hasPermission('Sales.Create'));
  readonly canCreatePurchase = computed(() => this.auth.hasPermission('Purchase.Create'));

  readonly catalogue = computed(() => this.saved()?.catalogue ?? []);
  private readonly definitions = computed(() => new Map(this.catalogue().map((d) => [d.key, d])));
  /** What the grid renders: the draft while editing, else the saved layout. */
  readonly placements = computed(() => (this.editing() ? this.draft() : (this.saved()?.widgets ?? [])));
  /** AC-4: the catalogue minus what is already placed. */
  readonly available = computed(() => {
    const placed = new Set(this.draft().map((p) => p.key));
    return this.catalogue().filter((d) => !placed.has(d.key));
  });
  /** R4-OQ15: Customise is offered to everyone who can see at least one widget. */
  readonly canCustomise = computed(() => this.catalogue().length > 0);
  readonly dirty = computed(() => this.editing() && signature(this.draft()) !== signature(this.saved()?.widgets ?? []));

  /** Inputs handed to every widget, stable between refreshes. */
  readonly widgetInputs = computed(() => {
    const refresh = this.refreshTick();
    return Object.fromEntries(
      Object.keys(this.components).map((key) => [key, { refresh, onForbidden: () => this.hideForbidden(key) }]),
    );
  });

  ngOnInit(): void {
    this.loadLayout();
  }

  ngOnDestroy(): void {
    // A branch switch re-creates this page: keep the unsaved edits for the new instance (EC-8). Leaving the page drops them.
    if (this.context.contextVersion() === this.startVersion) this.service.setDraft(null);
  }

  hasUnsavedChanges(): boolean {
    return this.dirty();
  }

  label(key: string): string {
    return this.definitions().get(key)?.label ?? key;
  }

  allowedSizes(key: string): WidgetSize[] {
    return this.definitions().get(key)?.allowedSizes ?? [];
  }

  // ---- fixed area ---------------------------------------------------------------------------------------------------------

  goToNewSale(): void {
    this.router.navigateByUrl('/sales/new');
  }

  goToNewPurchase(): void {
    this.router.navigateByUrl('/purchases/new');
  }

  /** Reloads the data of every placed widget; edit mode and the draft stay as they are (AC-20). */
  refresh(): void {
    this.refreshTick.update((n) => n + 1);
  }

  onCompanyViewChange(): void {
    this.refresh();
  }

  loadLayout(): void {
    this.loading.set(true);
    this.loadError.set(false);
    this.service.layout().subscribe({
      next: (res) => {
        this.applyLayout(res);
        this.loading.set(false);
        const restored = this.service.draft();
        if (restored) {
          const known = new Set(this.catalogue().map((d) => d.key));
          this.setDraft(restored.filter((p) => known.has(p.key)));
          this.editing.set(true);
        }
      },
      error: () => {
        this.loadError.set(true);
        this.loading.set(false);
      },
    });
  }

  // ---- edit mode ----------------------------------------------------------------------------------------------------------

  customise(): void {
    this.setDraft(this.saved()?.widgets ?? []);
    this.saveError.set(null);
    this.editing.set(true);
    this.announce('Edit mode on. Use the buttons on each widget to move, resize or remove it.');
  }

  cancel(): void {
    this.leaveEdit();
    this.announce('Changes discarded.');
  }

  async resetToDefault(): Promise<void> {
    const ok = await this.confirm.ask({
      title: 'Reset to default?',
      body: 'Your saved layout will be removed and the dashboard will show the standard layout again.',
      confirmLabel: 'Reset',
      destructive: true,
    });
    if (!ok) return;
    this.saving.set(true);
    this.service.resetLayout().subscribe({
      next: () => {
        this.service.layout().subscribe({
          next: (res) => {
            this.applyLayout(res);
            this.leaveEdit();
            this.saving.set(false);
            this.toast.info('Dashboard reset to the default layout.');
            this.announce('Dashboard reset to the default layout.');
          },
          error: () => {
            // The saved layout is gone; the page still shows the old one until it is reloaded.
            this.saving.set(false);
            this.leaveEdit();
            this.loadError.set(true);
          },
        });
      },
      error: (err: unknown) => {
        this.saving.set(false);
        const message = problemMessage(toProblem(err));
        this.saveError.set(message);
        this.toast.error(message);
      },
    });
  }

  save(): void {
    const current = this.saved();
    if (!current || this.saving()) return;
    this.saving.set(true);
    this.saveError.set(null);
    this.service
      .saveLayout({ version: current.version, widgets: this.draft().map((p) => ({ key: p.key, size: p.size, settings: p.settings ?? null })) })
      .subscribe({
        next: (res) => {
          this.applyLayout(res);
          this.leaveEdit();
          this.saving.set(false);
          this.toast.info('Dashboard saved.');
          this.announce('Dashboard saved.');
        },
        error: (err: unknown) => {
          // EC-12: the edits stay on screen.
          this.saving.set(false);
          const message = problemMessage(toProblem(err));
          this.saveError.set(message);
          this.toast.error(message);
        },
      });
  }

  addWidget(def: DashboardWidgetDefinition): void {
    if (this.draft().some((p) => p.key === def.key)) return;
    this.setDraft([...this.draft(), { key: def.key, size: def.defaultSize, settings: null }]);
    this.announce(`${def.label} added at position ${this.draft().length} of ${this.draft().length}.`);
  }

  removeWidget(index: number): void {
    const list = [...this.draft()];
    const [gone] = list.splice(index, 1);
    if (!gone) return;
    this.setDraft(list);
    this.announce(`${this.label(gone.key)} removed. ${list.length} widget${list.length === 1 ? '' : 's'} left.`);
    this.focusAfterRender(() => this.host.nativeElement.querySelector<HTMLElement>('.add-wrap button'));
  }

  move(index: number, action: MoveAction): void {
    const list = [...this.draft()];
    const target = action === 'up' ? index - 1 : index + 1;
    if (target < 0 || target >= list.length) return;
    this.reorder(list, index, target, action);
  }

  drop(event: CdkDragDrop<unknown>): void {
    // CDK's sorting cannot track a wrapping grid of mixed widths (its currentIndex is unreliable), so the live
    // re-sort is disabled and the target is the cell under the drop point, resolved in the rendered (= draft) order.
    const cells = Array.from(this.host.nativeElement.querySelectorAll<HTMLElement>('.widget-cell'));
    const to = dropTargetIndex(
      cells.map((c) => c.getBoundingClientRect()),
      event.dropPoint,
    );
    if (to < 0 || to === event.previousIndex || event.previousIndex >= this.draft().length) return;
    this.reorder([...this.draft()], event.previousIndex, to, null);
  }

  setSize(index: number, size: WidgetSize): void {
    const list = this.draft().map((p, i) => (i === index ? { ...p, size } : p));
    this.setDraft(list);
    this.announce(`${this.label(list[index].key)} size set to ${WIDGET_SIZE_LABEL[size]}.`);
  }

  // ---- internals ----------------------------------------------------------------------------------------------------------

  private reorder(list: DashboardWidgetPlacement[], from: number, to: number, action: MoveAction | null): void {
    const key = list[from].key;
    moveItemInArray(list, from, to);
    this.setDraft(list);
    this.announce(`${this.label(key)} moved to position ${to + 1} of ${list.length}.`);
    if (action) {
      this.focusAfterRender(() => {
        const cell = this.host.nativeElement.querySelector(`[data-widget-key="${key}"]`);
        const first = cell?.querySelector<HTMLButtonElement>(`[data-action="${action}"]`);
        // At the end of the list the button is disabled: keep focus on the opposite arrow.
        return first && !first.disabled ? first : cell?.querySelector<HTMLButtonElement>(`[data-action="${action === 'up' ? 'down' : 'up'}"]`);
      });
    }
  }

  /** The server answered 403 for a placed widget: the permission was removed mid-session, so hide it (BR-3). */
  private hideForbidden(key: string): void {
    this.saved.update((s) =>
      s ? { ...s, widgets: s.widgets.filter((w) => w.key !== key), catalogue: s.catalogue.filter((d) => d.key !== key) } : s,
    );
    if (this.editing()) this.setDraft(this.draft().filter((p) => p.key !== key));
  }

  private applyLayout(res: DashboardLayout): void {
    // BR-2 / AC-23: keys the frontend has no component for are ignored.
    this.saved.set({
      ...res,
      widgets: res.widgets.filter((w) => isKnownWidget(w.key)),
      catalogue: res.catalogue.filter((d) => isKnownWidget(d.key)),
    });
  }

  private setDraft(list: DashboardWidgetPlacement[]): void {
    this.draft.set(list);
    this.service.setDraft(list);
  }

  private leaveEdit(): void {
    this.editing.set(false);
    this.showCatalogue.set(false);
    this.saveError.set(null);
    this.draft.set([]);
    this.service.setDraft(null);
  }

  private announce(message: string): void {
    // A repeated identical message must still be re-announced.
    this.announcement.set(this.announcement() === message ? message + '\u200b' : message);
  }

  private focusAfterRender(find: () => HTMLElement | null | undefined): void {
    afterNextRender(() => find()?.focus(), { injector: this.injector });
  }
}

function signature(list: readonly DashboardWidgetPlacement[]): string {
  return JSON.stringify(list.map((p) => [p.key, p.size]));
}
