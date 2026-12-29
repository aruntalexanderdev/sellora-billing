import { Component, DestroyRef, OnInit, computed, inject, input, model, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subject, catchError, debounceTime, map, of, switchMap } from 'rxjs';
import type { OfferPickerCategory, OfferPickerProduct, OfferPickerResult, OfferTarget } from '../offers.models';
import { OffersService } from '../offers.service';
import { targetText } from '../offer-text';

export const PICKER_DEBOUNCE_MS = 250;
const NOTHING: OfferPickerResult = { categories: [], products: [], hasMore: false, exact: false };

interface Lookup {
  search: string;
  category: OfferPickerCategory | null;
  page: number;
  /** Enter was pressed (a barcode scanner does that): a barcode match is added at once. */
  scan: boolean;
}

export const targetKey = (t: Pick<OfferTarget, 'targetType' | 'productId' | 'productUnitId' | 'categoryId' | 'subcategoryId'>): string =>
  [t.targetType, t.productId ?? t.categoryId ?? t.subcategoryId, t.productUnitId ?? ''].join(':');

export function categoryTarget(c: OfferPickerCategory): OfferTarget {
  const sub = c.targetType === 'Subcategory';
  return { targetType: c.targetType, productId: null, productUnitId: null, categoryId: sub ? null : c.id, subcategoryId: sub ? c.id : null, name: c.name, unitName: null, productCount: c.productCount };
}

export function productTarget(p: OfferPickerProduct): OfferTarget {
  return { targetType: 'Product', productId: p.productId, productUnitId: p.productUnitId, categoryId: null, subcategoryId: null, name: p.name, unitName: p.unitName, productCount: null };
}

/**
 * Picks what an offer applies to (R5a-D12): one search over categories, subcategories, items and barcodes; a scanned barcode adds its item at once; with an empty search the categories can be
 * opened and ticked. The server searches and pages, so it works with thousands of products. `byUnit` (a flat amount) offers product units only.
 */
@Component({
  selector: 'app-offer-item-picker',
  standalone: true,
  templateUrl: './item-picker.html',
  styleUrl: './item-picker.scss',
})
export class OfferItemPicker implements OnInit {
  private readonly service = inject(OffersService);
  private readonly destroyRef = inject(DestroyRef);

  readonly value = model.required<OfferTarget[]>();
  readonly byUnit = input(false);

  readonly search = signal('');
  readonly category = signal<OfferPickerCategory | null>(null);
  readonly result = signal<OfferPickerResult>(NOTHING);
  readonly loading = signal(true);
  readonly failed = signal(false);
  readonly notFound = signal<string | null>(null);

  private readonly lookups = new Subject<Lookup>();
  private readonly now = new Subject<Lookup>();
  private readonly pickedKeys = computed(() => new Set(this.value().map(targetKey)));
  private page = 1;
  private scanned: string | null = null;

  readonly label = targetText;
  readonly categoryTarget = categoryTarget;
  readonly productTarget = productTarget;
  readonly key = targetKey;
  /** With a flat amount the categories only help to browse: they cannot be ticked. */
  readonly tickable = computed(() => !this.byUnit());
  readonly empty = computed(() => !this.loading() && !this.failed() && this.result().categories.length === 0 && this.result().products.length === 0);

  ngOnInit(): void {
    // Typing is debounced; Enter, opening a category and "Show more" go at once. A newer lookup always wins.
    this.lookups.pipe(debounceTime(PICKER_DEBOUNCE_MS), takeUntilDestroyed(this.destroyRef)).subscribe((l) => {
      // Enter already asked for this text: asking again would cancel a scan that is still on its way.
      if (l.search === this.search() && l.search !== this.scanned) this.now.next(l);
    });
    this.now
      .pipe(
        switchMap((l) => {
          this.loading.set(true);
          this.failed.set(false);
          return this.service.items({ search: l.search, categoryId: l.category?.id ?? null, byUnit: this.byUnit(), page: l.page }).pipe(
            map((r) => ({ l, r: r as OfferPickerResult | null })),
            catchError(() => of({ l, r: null })),
          );
        }),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe(({ l, r }) => this.show(l, r));
    this.reload();
  }

  private show(l: Lookup, r: OfferPickerResult | null): void {
    this.loading.set(false);
    if (!r) {
      this.failed.set(true);
      return;
    }
    if (l.scan && r.exact) {
      for (const p of r.products) this.add(productTarget(p));
      this.search.set('');
      this.reload();
      return;
    }
    if (l.scan && r.products.length === 0 && r.categories.length === 0) this.notFound.set(l.search);
    this.page = l.page;
    this.result.update((old) => (l.page > 1 ? { ...r, categories: old.categories, products: [...old.products, ...r.products] } : r));
  }

  private lookup(page = 1, scan = false): Lookup {
    // A search always looks everywhere; the opened category only matters while browsing.
    return { search: this.search().trim(), category: this.search().trim() ? null : this.category(), page, scan };
  }

  onSearch(value: string): void {
    this.search.set(value);
    this.notFound.set(null);
    this.scanned = null;
    this.lookups.next({ ...this.lookup(), search: value });
  }

  onEnter(event: Event): void {
    event.preventDefault(); // never submits the form
    if (!this.search().trim()) return;
    this.scanned = this.search();
    this.now.next(this.lookup(1, true));
  }

  open(c: OfferPickerCategory): void {
    this.category.set(c);
    this.now.next(this.lookup());
  }

  back(): void {
    this.category.set(null);
    this.now.next(this.lookup());
  }

  more(): void {
    this.now.next(this.lookup(this.page + 1));
  }

  reload(): void {
    this.now.next(this.lookup());
  }

  picked(t: OfferTarget): boolean {
    return this.pickedKeys().has(targetKey(t));
  }

  toggle(t: OfferTarget): void {
    if (this.picked(t)) this.remove(t);
    else this.add(t);
  }

  private add(t: OfferTarget): void {
    if (!this.picked(t)) this.value.update((all) => [...all, t]);
  }

  remove(t: OfferTarget): void {
    const key = targetKey(t);
    this.value.update((all) => all.filter((x) => targetKey(x) !== key));
  }
}
