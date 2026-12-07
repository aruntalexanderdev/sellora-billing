import type { Routes } from '@angular/router';

/** Every signed-in user may open the Manuals page (MR2); per-manual permissions are applied by ManualsService. */
export const MANUALS_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () => import('./manual-list/manual-list').then((m) => m.ManualList),
    data: { group: 'Help', page: 'Manuals' },
  },
  {
    path: ':slug',
    loadComponent: () => import('./manual-viewer/manual-viewer').then((m) => m.ManualViewer),
    data: { group: 'Help', page: 'Manual' },
  },
];
