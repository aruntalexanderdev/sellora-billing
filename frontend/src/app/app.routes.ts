import { Routes } from '@angular/router';
import { Shell } from './layout/shell/shell';
import { Login } from './features/auth/login/login';
import { ForgotPassword } from './features/auth/forgot-password/forgot-password';
import { authGuard, permissionGuard } from './core/auth/auth.guard';
import { unsavedChangesGuard } from './core/unsaved-changes.guard';

// D8: login / forgot-password / no-branch-access and the shell are eager; every feature area is a lazy `loadChildren`
// tree in features/<area>/<area>.routes.ts (URL paths are unchanged from before the split).
export const routes: Routes = [
  { path: 'login', component: Login },
  { path: 'forgot-password', component: ForgotPassword },
  {
    path: 'no-branch-access',
    loadComponent: () => import('./features/no-branch-access/no-branch-access').then((m) => m.NoBranchAccess),
  },
  // D7: the platform console has its own layout/session and sits outside the company shell.
  { path: 'platform', loadChildren: () => import('./features/platform/platform.routes').then((m) => m.PLATFORM_ROUTES) },
  // Shell-less print route (PD-D6): no nav/sidebar.
  // Report print (P4): literal `report` segment, declared before the document route so `print/report/x` never reads as docType=report.
  { path: 'print/report/:key', canActivate: [authGuard], loadComponent: () => import('./features/print/report-print-page').then((m) => m.ReportPrintPage) },
  // Print settings test page: literal segment, declared before the document route for the same reason.
  {
    path: 'print/settings-test/:key',
    canActivate: [authGuard, permissionGuard('PrintSettings.Manage')],
    loadComponent: () => import('./features/masters/print-settings/print-test-page/print-test-page').then((m) => m.PrintTestPage),
  },
  { path: 'print/:docType/:id', canActivate: [authGuard], loadComponent: () => import('./features/print/print-page').then((m) => m.PrintPage) },
  {
    path: '',
    component: Shell,
    canActivate: [authGuard],
    canActivateChild: [authGuard], // forgot-password BR7: re-checked on every in-shell navigation
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'dashboard' },
      {
        path: 'dashboard',
        loadComponent: () => import('./features/dashboard/dashboard-page/dashboard-page').then((m) => m.DashboardPage),
        canDeactivate: [unsavedChangesGuard], // R4 AC-25: edit mode with unsaved layout changes
        data: { group: 'Dashboard', page: 'Dashboard' },
      },
      {
        path: 'ui-showcase',
        loadComponent: () => import('./features/ui-showcase/ui-showcase').then((m) => m.UiShowcase),
        data: { group: 'Developer', page: 'UI Kit' },
      },
      {
        path: 'profile',
        loadComponent: () => import('./features/profile/profile-page/profile-page').then((m) => m.ProfilePage),
        data: { group: 'Account', page: 'My Profile' },
      },
      {
        path: 'permission-denied',
        loadComponent: () => import('./features/permission-denied/permission-denied').then((m) => m.PermissionDenied),
        data: { group: 'System', page: 'Permission denied' },
      },

      { path: 'administration', loadChildren: () => import('./features/administration/administration.routes').then((m) => m.ADMINISTRATION_ROUTES) },
      { path: 'company', loadChildren: () => import('./features/company/company.routes').then((m) => m.COMPANY_ROUTES) },
      { path: 'inventory', loadChildren: () => import('./features/inventory/inventory.routes').then((m) => m.INVENTORY_ROUTES) },
      { path: 'purchases', loadChildren: () => import('./features/purchases/purchases.routes').then((m) => m.PURCHASES_ROUTES) },
      { path: 'sales', loadChildren: () => import('./features/sales/sales.routes').then((m) => m.SALES_ROUTES) },
      { path: 'accounts', loadChildren: () => import('./features/accounts/accounts.routes').then((m) => m.ACCOUNTS_ROUTES) },
      { path: 'reports', loadChildren: () => import('./features/reports/reports.routes').then((m) => m.REPORTS_ROUTES) },
      { path: 'manuals', loadChildren: () => import('./features/manuals/manuals.routes').then((m) => m.MANUALS_ROUTES) },
    ],
  },
];
