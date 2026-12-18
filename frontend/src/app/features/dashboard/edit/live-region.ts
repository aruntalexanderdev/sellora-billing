import { Component, input } from '@angular/core';

/** R4-OQ16: announces each layout change (move, resize, add, remove) to assistive technology. */
@Component({
  selector: 'app-live-region',
  standalone: true,
  styles: [`
    :host { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }
  `],
  template: `<div role="status" aria-live="polite" aria-atomic="true" data-testid="dashboard-live">{{ message() }}</div>`,
})
export class LiveRegion {
  readonly message = input('');
}
