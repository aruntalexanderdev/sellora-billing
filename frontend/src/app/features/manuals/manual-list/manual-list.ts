import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { useRouteSearch } from '../../../shared/scope/route-search';
import { UiBadge } from '../../../shared/ui/badge/badge';
import { ManualSearchService, type ManualSectionMatch } from '../manual-search';
import type { ManualDef } from '../manuals.catalog';
import { ManualsService } from '../manuals.service';

/** Matching sections listed under a manual card while filtering. */
const SECTION_LIMIT = 5;

interface Card {
  manual: ManualDef;
  sections: ManualSectionMatch[];
  moreSections: number;
}

@Component({
  selector: 'app-manual-list',
  standalone: true,
  imports: [RouterLink, UiBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './manual-list.html',
  styleUrl: './manual-list.scss',
})
export class ManualList {
  private readonly service = inject(ManualsService);
  private readonly manualSearch = inject(ManualSearchService);

  private readonly all = this.service.visible();
  protected readonly query = signal('');

  /**
   * No filter: every readable manual in catalogue order. Filter: manuals matching on their catalogue entry or contents
   * (global search "See all manuals" opens this page with `?search=`, BR10), best first, with the matching sections.
   */
  protected readonly cards = computed<Card[]>(() => {
    const q = this.query().trim();
    if (!q) return this.all.map((manual) => ({ manual, sections: [], moreSections: 0 }));
    return this.manualSearch.match(q).map((m) => ({
      manual: m.manual,
      sections: m.sections.slice(0, SECTION_LIMIT),
      moreSections: Math.max(0, m.sections.length - SECTION_LIMIT),
    }));
  });

  constructor() {
    this.manualSearch.preload();
    useRouteSearch(this.query, () => undefined);
  }
}
