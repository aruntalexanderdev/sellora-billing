import { DestroyRef, WritableSignal, inject } from '@angular/core';
import { ActivatedRoute } from '@angular/router';

/**
 * Global search "See all" (BR10): a list screen opened with `?search=term` starts with that term in its own search box,
 * and re-runs when the same list is opened again with another term. Call in an injection context, after the `search`
 * signal is declared. `reload` must reset the page and load.
 */
export function useRouteSearch(search: WritableSignal<string>, reload: () => void): void {
  const route = inject(ActivatedRoute, { optional: true });
  if (!route) return;
  const read = (): string => (route.snapshot.queryParamMap.get('search') ?? '').trim();
  const initial = read();
  if (initial) search.set(initial);
  const sub = route.queryParamMap.subscribe((params) => {
    const next = (params.get('search') ?? '').trim();
    if (next && next !== search()) {
      search.set(next);
      reload();
    }
  });
  inject(DestroyRef).onDestroy(() => sub.unsubscribe());
}
