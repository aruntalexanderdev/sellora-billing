import { Location } from '@angular/common';
import { ChangeDetectionStrategy, Component, ElementRef, afterRenderEffect, inject, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { type Observable, catchError, map, of, startWith, switchMap } from 'rxjs';
import type { ManualDef } from '../manuals.catalog';
import { ManualsService } from '../manuals.service';
import type { MdDocument } from '../markdown';

type ViewState =
  | { kind: 'loading'; manual: ManualDef }
  | { kind: 'ready'; manual: ManualDef; doc: MdDocument }
  | { kind: 'error'; manual: ManualDef }
  | { kind: 'not-found' };

/**
 * `/manuals/:slug#section`. Renders the manual through Angular's sanitizer ([innerHTML]); heading ids are applied
 * to the DOM afterwards from the renderer's heading list, so deep links work whatever the sanitizer keeps.
 */
@Component({
  selector: 'app-manual-viewer',
  standalone: true,
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './manual-viewer.html',
  styleUrl: './manual-viewer.scss',
})
export class ManualViewer {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly service = inject(ManualsService);
  private readonly location = inject(Location);

  private readonly content = viewChild<ElementRef<HTMLElement>>('content');

  protected readonly fragment = toSignal(this.route.fragment, { initialValue: null });
  protected readonly state = toSignal(
    this.route.paramMap.pipe(
      switchMap((params): Observable<ViewState> => {
        const manual = this.service.get(params.get('slug') ?? '');
        if (!manual) return of({ kind: 'not-found' });
        return this.service.load(manual).pipe(
          map((doc): ViewState => ({ kind: 'ready', manual, doc })),
          catchError(() => of<ViewState>({ kind: 'error', manual })),
          startWith<ViewState>({ kind: 'loading', manual }),
        );
      }),
    ),
    { initialValue: { kind: 'not-found' } as ViewState },
  );

  constructor() {
    afterRenderEffect(() => {
      const state = this.state();
      const fragment = this.fragment();
      const host = this.content()?.nativeElement;
      if (state.kind !== 'ready' || !host) return;
      const nodes = host.querySelectorAll('h2, h3');
      state.doc.headings.forEach((h, i) => nodes[i]?.setAttribute('id', h.id));
      if (fragment) this.scrollTo(fragment);
    });
  }

  /** In-content links: `#section` scrolls within the manual, `/path` navigates in the app, external links open a new tab. */
  protected onContentClick(event: MouseEvent): void {
    const link = (event.target as Element | null)?.closest('a');
    const href = link?.getAttribute('href');
    if (!link || !href || link.getAttribute('target') || event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return;
    if (href.startsWith('#')) {
      event.preventDefault();
      this.goTo(href.slice(1));
    } else if (href.startsWith('/')) {
      event.preventDefault();
      void this.router.navigateByUrl(href);
    }
  }

  /** Real href for the contents list (copy link / open in new tab); a plain click is handled by goTo. */
  protected sectionHref(slug: string, id: string): string {
    return this.location.prepareExternalUrl(`/manuals/${slug}#${id}`);
  }

  protected goTo(id: string): void {
    this.scrollTo(id);
    void this.router.navigate([], { relativeTo: this.route, fragment: id });
  }

  private scrollTo(id: string): void {
    // Compare ids instead of building a selector from the URL fragment.
    const host = this.content()?.nativeElement;
    const el = host ? Array.from(host.querySelectorAll('h2[id], h3[id]')).find((h) => h.id === id) : undefined;
    el?.scrollIntoView?.({ block: 'start' });
  }
}
