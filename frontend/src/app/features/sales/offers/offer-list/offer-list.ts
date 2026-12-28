import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { AuthService } from '../../../../core/auth/auth.service';
import { UiButton } from '../../../../shared/ui/button/button';
import { UiDataTable } from '../../../../shared/ui/data-table/data-table';
import type { DataTableColumn, DataTableRow, DataTableState } from '../../../../shared/ui/data-table/data-table.types';
import { HelpLink } from '../../../../shared/ui/help-link/help-link';
import { HELP_TARGETS } from '../../../manuals/manuals.catalog';
import type { OfferItem, OfferStatus } from '../offers.models';
import { OffersService } from '../offers.service';
import { OFFER_STATUSES, appliesToText, branchesText, discountText, statusLabel, statusTone, wallTime } from '../offer-text';

export const OFFER_PAGE_SIZE = 20;
const SEARCH_DEBOUNCE_MS = 300;

/** Offers the user may see (R5a): the company's offers and, for a branch, its own. The server decides which and works out each status. */
@Component({
  selector: 'app-offer-list',
  standalone: true,
  imports: [UiButton, UiDataTable, HelpLink],
  templateUrl: './offer-list.html',
  styleUrl: './offer-list.scss',
})
export class OfferList implements OnInit, OnDestroy {
  private readonly service = inject(OffersService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private searchTimer: ReturnType<typeof setTimeout> | undefined;
  private seq = 0;

  readonly help = HELP_TARGETS.offers;
  readonly status = signal<OfferStatus | null>(null);
  readonly search = signal('');
  readonly page = signal(1);
  readonly state = signal<DataTableState>('loading');
  readonly items = signal<OfferItem[]>([]);
  readonly total = signal(0);
  readonly counts = signal<Partial<Record<OfferStatus, number>>>({});

  readonly canManage = computed(() => this.auth.hasPermission('Offers.Manage'));
  readonly hasMore = computed(() => this.page() * OFFER_PAGE_SIZE < this.total());
  readonly allCount = computed(() => Object.values(this.counts()).reduce((t, n) => t + (n ?? 0), 0));
  /** Only statuses that have offers get a tab (and the chosen one, so it never disappears under the user). */
  readonly tabs = computed(() =>
    OFFER_STATUSES.filter((s) => (this.counts()[s.status] ?? 0) > 0 || s.status === this.status()).map((s) => ({ ...s, count: this.counts()[s.status] ?? 0 })),
  );

  readonly cols: DataTableColumn[] = [{ label: 'Offer' }, { label: 'Discount' }, { label: 'Where' }, { label: 'Valid' }, { label: 'Status' }];
  readonly rows = computed<DataTableRow[]>(() =>
    this.items().map((o) => ({
      cells: [
        { kind: 'link', text: o.name, onClick: () => this.router.navigate(['/sales/offers', o.id]) },
        { kind: 'text', text: discountText(o), sub: appliesToText(o, 2), wrap: 'normal' },
        { kind: 'text', text: branchesText(o), sub: o.branch ? 'Branch offer' : 'Company offer', wrap: 'normal' },
        { kind: 'text', text: wallTime(o.startsAt), sub: `to ${wallTime(o.endsAt)}`, wrap: 'normal' },
        { kind: 'badge', text: statusLabel(o.status), tone: statusTone(o.status) },
      ],
    })),
  );
  readonly emptyBody = computed(() => (this.search() || this.status() ? 'No offers match. Clear the search or choose another tab.' : 'An offer takes its discount off at billing by itself, without a cashier doing anything.'));

  ngOnInit(): void {
    this.load();
  }

  ngOnDestroy(): void {
    clearTimeout(this.searchTimer);
  }

  setStatus(status: OfferStatus | null): void {
    this.status.set(status);
    this.page.set(1);
    this.load();
  }

  onSearch(value: string): void {
    this.search.set(value);
    clearTimeout(this.searchTimer);
    this.searchTimer = setTimeout(() => {
      this.page.set(1);
      this.load();
    }, SEARCH_DEBOUNCE_MS);
  }

  onPage(page: number): void {
    this.page.set(page);
    this.load();
  }

  create(): void {
    this.router.navigate(['/sales/offers/new']);
  }

  load(): void {
    const seq = ++this.seq;
    this.state.set('loading');
    this.service.list({ status: this.status(), search: this.search(), page: this.page(), pageSize: OFFER_PAGE_SIZE }).subscribe({
      next: (res) => {
        if (seq !== this.seq) return; // a newer search or tab is on its way
        this.items.set(res.items);
        this.total.set(res.total);
        this.counts.set(res.counts);
        this.state.set('ready');
      },
      error: () => {
        if (seq === this.seq) this.state.set('error');
      },
    });
  }
}
