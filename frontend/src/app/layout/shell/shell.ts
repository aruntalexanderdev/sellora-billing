import { Component, DestroyRef, computed, inject, signal, viewChild } from '@angular/core';
import { Router, RouterOutlet } from '@angular/router';
import { Sidebar } from '../sidebar/sidebar';
import { Header } from '../header/header';
import { SearchPalette } from '../header/search-palette';
import { UiToastHost } from '../../shared/ui/toast/toast-host';
import { UiConfirmDialogHost } from '../../shared/ui/confirm-dialog/confirm-dialog-host';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { problemMessage, toProblem } from '../../core/http/api-errors';
import { NAV_DEF, filterNav } from './nav-def';
import type { SidebarNavGroup } from '../sidebar/sidebar.types';
import { openPushLinkOnce } from '../../features/notifications/push/push-link';

const SIDEBAR_STORAGE_KEY = 'sellora.sidebarOpen';
const DESKTOP_BREAKPOINT = 900;

function isDesktopWidth(): boolean {
  return window.innerWidth >= DESKTOP_BREAKPOINT;
}

// On desktop the sidebar defaults to whatever the user last chose (persisted, "stick" vs
// collapsed). On mobile it always starts closed — the drawer is an overlay, not a fixed pane.
function readInitialSidebarOpen(): boolean {
  if (!isDesktopWidth()) return false;
  try {
    const stored = localStorage.getItem(SIDEBAR_STORAGE_KEY);
    return stored === null ? true : stored === 'true';
  } catch {
    return true;
  }
}

@Component({
  selector: 'app-shell',
  standalone: true,
  imports: [RouterOutlet, Sidebar, Header, SearchPalette, UiToastHost, UiConfirmDialogHost],
  templateUrl: './shell.html',
  styleUrl: './shell.scss',
})
export class Shell {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly context = inject(ContextService);
  private readonly toast = inject(ToastService);

  private readonly outlet = viewChild(RouterOutlet);

  readonly currentUser = this.auth.currentUser;
  readonly userInitials = computed(() => {
    const u = this.currentUser();
    return u ? `${u.firstName[0] ?? ''}${u.lastName[0] ?? ''}` : '';
  });

  readonly navGroups = computed<SidebarNavGroup[]>(() =>
    filterNav(NAV_DEF, {
      hasPermission: (code) => this.auth.hasPermission(code),
      hasGovernance: (code) => this.context.hasGovernance(code),
    }),
  );

  readonly companyName = computed(() => this.context.company()?.name ?? this.currentUser()?.companyName ?? '');
  readonly companyId = computed(() => this.context.company()?.id ?? '');
  readonly branchName = computed(() => (this.context.workingBranch()?.name ?? ''));
  readonly companies = this.context.companies;
  readonly allowedBranches = this.context.allowedBranches;
  readonly workingBranchId = computed(() => (this.context.workingBranch()?.id ?? ''));
  /** Changes on branch switch: the routed component is re-created, so every screen re-fetches for the new branch. */
  readonly contextKey = computed(() => [this.context.contextVersion()]);

  readonly sidebarOpen = signal(readInitialSidebarOpen());

  constructor() {
    // D3: let the context service ask the routed component whether it has unsaved changes before switching.
    const unregister = this.context.registerUnsavedProbe(() => {
      const outlet = this.outlet();
      const component = outlet?.isActivated ? (outlet.component as { hasUnsavedChanges?: () => boolean }) : null;
      return component?.hasUnsavedChanges?.() ?? false;
    });
    inject(DestroyRef).onDestroy(unregister);
    // N5: a push notification click lands on /?notification=<id>; open it through the normal flow.
    openPushLinkOnce();
  }

  switchBranch(branchId: string): void {
    void this.context.switchBranch(branchId);
  }

  async switchCompany(companyId: string): Promise<void> {
    if (companyId === this.context.company()?.id) return;
    if (!(await this.context.confirmDiscardIfDirty())) return;
    this.context.switchCompany(companyId).subscribe({
      error: (err: unknown) => this.toast.error(problemMessage(toProblem(err))),
    });
  }

  toggleSidebar(): void {
    const desktop = isDesktopWidth();
    this.sidebarOpen.update((v) => {
      const next = !v;
      if (desktop) this.persistSidebarPreference(next);
      return next;
    });
  }

  openSidebar(): void {
    if (this.sidebarOpen()) return;
    this.sidebarOpen.set(true);
    if (isDesktopWidth()) this.persistSidebarPreference(true);
  }

  /** A menu link was chosen: the mobile drawer closes; the desktop pane stays as the user set it. */
  onSidebarNavigate(): void {
    if (!isDesktopWidth()) this.sidebarOpen.set(false);
  }

  closeSidebar(): void {
    this.sidebarOpen.set(false);
    if (isDesktopWidth()) this.persistSidebarPreference(false);
  }

  private persistSidebarPreference(open: boolean): void {
    try {
      localStorage.setItem(SIDEBAR_STORAGE_KEY, String(open));
    } catch {
      // per-viewer convenience only — safe to ignore storage failures
    }
  }

  signOut(): void {
    this.auth.logout();
    this.router.navigateByUrl('/login');
  }
}
