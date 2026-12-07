import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { UiBadge } from '../../../shared/ui/badge/badge';
import { ManualsService } from '../manuals.service';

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

  private readonly all = this.service.visible();
  protected readonly query = signal('');
  protected readonly manuals = computed(() => {
    const q = this.query().trim().toLowerCase();
    if (!q) return this.all;
    return this.all.filter((m) => [m.title, m.description, ...m.topics].some((t) => t.toLowerCase().includes(q)));
  });
}
