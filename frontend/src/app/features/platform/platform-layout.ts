import { Component, DestroyRef, ElementRef, HostListener, Injector, afterNextRender, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { PlatformAuthService } from '../../core/platform/platform-auth.service';
import { PlatformService } from './platform.service';
import { UiToastHost } from '../../shared/ui/toast/toast-host';

/**
 * D7: the platform console's own layout (outside the company shell; no company/branch selector, no link back into the company app).
 * Desktop: one top bar with the nav inline. ≤ 900px (bp.tablet): the nav and the operator name move into a drawer
 * opened by the menu button, like the company shell's sidebar.
 */
@Component({
  selector: 'app-platform-layout',
  standalone: true,
  imports: [RouterOutlet, RouterLink, RouterLinkActive, UiToastHost],
  template: `
    <header class="bar">
      <button
        type="button"
        class="menu-btn"
        aria-label="Open navigation menu"
        aria-controls="platform-nav"
        [attr.aria-expanded]="menuOpen()"
        (click)="toggleMenu()"
        #menuBtn
      >
        <span></span><span></span><span></span>
      </button>
      <strong class="brand">Sellora Platform Console</strong>
      @if (menuOpen()) {
        <div class="backdrop" (click)="closeMenu()"></div>
      }
      <nav id="platform-nav" [class.open]="menuOpen()" aria-label="Platform console" #nav>
        <div class="drawer-head">
          <strong>Platform Console</strong>
          <span class="drawer-who">{{ platform.user()?.name }}</span>
        </div>
        <a routerLink="/platform/companies" routerLinkActive="on">Companies</a>
        <a routerLink="/platform/units" routerLinkActive="on">Units</a>
        <a routerLink="/platform/currencies" routerLinkActive="on">Currencies</a>
        <a routerLink="/platform/countries" routerLinkActive="on">Countries</a>
        <a routerLink="/platform/states" routerLinkActive="on">States</a>
        <a routerLink="/platform/ai-providers" routerLinkActive="on" data-testid="nav-ai-providers">AI providers</a>
        <a routerLink="/platform/payment-gateways" routerLinkActive="on" data-testid="nav-payment-gateways">Payment gateways</a>
        <a routerLink="/platform/db-releases" routerLinkActive="on">Database releases</a>
        @if (dataResetEnabled()) {
          <a routerLink="/platform/data-reset" routerLinkActive="on" data-testid="nav-data-reset">Data reset</a>
        }
      </nav>
      <span class="spacer"></span>
      <span class="who">{{ platform.user()?.name }}</span>
      <button type="button" class="out" (click)="signOut()" aria-label="Sign out" title="Sign out">
        <svg class="out-icon" viewBox="0 0 20 20" width="16" height="16" aria-hidden="true">
          <path d="M8 3H4.5A1.5 1.5 0 0 0 3 4.5v11A1.5 1.5 0 0 0 4.5 17H8M13 6l4 4-4 4M17 10H8" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/>
        </svg>
        <span class="out-text">Sign out</span>
      </button>
    </header>
    <main class="page" [attr.inert]="menuOpen() ? '' : null"><router-outlet /></main>
    <ui-toast-host />
  `,
  styles: [`
    :host { display: block; min-height: 100vh; background: var(--color-bg); }
    .bar { display: flex; align-items: center; gap: 22px; padding: 12px 24px; background: var(--color-sidebar-bg); color: #fff; }
    .brand { flex: none; }
    nav { display: flex; flex-wrap: wrap; gap: 6px; min-width: 0; }
    nav a { color: var(--color-sidebar-text); padding: 6px 12px; border-radius: 6px; font-size: 13.5px; font-weight: 600; text-decoration: none; white-space: nowrap; }
    nav a.on, nav a:hover { background: var(--color-sidebar-hover); color: #fff; }
    .spacer { flex: 1; }
    .who { font-size: 13px; color: var(--color-sidebar-text); white-space: nowrap; }
    .out { display: inline-flex; align-items: center; gap: 6px; flex: none; background: none; border: 1px solid var(--color-sidebar-border); color: #fff; padding: 6px 12px; border-radius: 6px; cursor: pointer; font-weight: 600; }
    .out-icon { display: none; }
    .menu-btn, .drawer-head, .backdrop { display: none; }
    .page { max-width: 1100px; margin: 0 auto; padding: 24px; }

    /* ≤ 900px = bp.tablet (inline styles do not @use the tokens): nav in a left drawer. */
    @media (max-width: 900px) {
      .bar { position: sticky; top: 0; z-index: 30; gap: 12px; padding: 10px 16px; }
      .brand { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: 15px; }
      .menu-btn {
        display: flex; flex: none; flex-direction: column; justify-content: center; gap: 4px;
        width: 40px; height: 40px; padding: 0 10px; border-radius: 6px;
        border: 1px solid var(--color-sidebar-border); background: none; cursor: pointer;
      }
      .menu-btn span { display: block; height: 2px; border-radius: 1px; background: #fff; }
      .backdrop { display: block; position: fixed; inset: 0; background: rgba(10, 16, 18, .45); z-index: 40; }
      nav {
        position: fixed; top: 0; bottom: 0; left: 0; z-index: 50;
        width: min(280px, 85vw); flex-direction: column; flex-wrap: nowrap; gap: 2px;
        padding: 16px 12px calc(16px + env(safe-area-inset-bottom, 0px));
        background: var(--color-sidebar-bg); overflow-y: auto;
        transform: translateX(-100%); visibility: hidden;
        /* visibility flips after the slide-out, so links leave the tab order only once the drawer is gone */
        transition: transform .2s ease, visibility 0s linear .2s;
      }
      nav.open { transform: none; visibility: visible; transition: transform .2s ease, visibility 0s; }
      nav a { padding: 11px 12px; font-size: 14.5px; }
      .drawer-head { display: grid; gap: 2px; padding: 4px 12px 14px; margin-bottom: 8px; border-bottom: 1px solid var(--color-sidebar-border); }
      .drawer-who { font-size: 12.5px; color: var(--color-sidebar-muted); }
      .who { display: none; }
      .out { width: 40px; height: 40px; padding: 0; justify-content: center; }
      .out-icon { display: block; }
      .out-text { display: none; }
      .page { padding: 18px 16px 40px; }
    }
    @media (prefers-reduced-motion: reduce) { nav { transition: none; } }
  `],
})
export class PlatformLayout {
  readonly platform = inject(PlatformAuthService);
  private readonly router = inject(Router);
  private readonly service = inject(PlatformService);
  /** The nav link is offered only when the server switch Platform:DataResetEnabled is on; any error keeps it hidden. */
  readonly dataResetEnabled = signal(false);
  /** Drawer state (≤ 900px only; the nav is inline on desktop). Closed on navigation and Esc. */
  readonly menuOpen = signal(false);
  private readonly menuBtn = viewChild.required<ElementRef<HTMLButtonElement>>('menuBtn');
  private readonly nav = viewChild.required<ElementRef<HTMLElement>>('nav');
  private readonly injector = inject(Injector);

  constructor() {
    this.router.events
      .pipe(filter((e) => e instanceof NavigationEnd), takeUntilDestroyed(inject(DestroyRef)))
      .subscribe(() => this.menuOpen.set(false));
    this.service.dataResetStatus().subscribe({
      next: (s) => this.dataResetEnabled.set(s.enabled === true),
      error: () => this.dataResetEnabled.set(false),
    });
  }

  /** Opening moves focus to the first link; the page behind is inert while open. */
  toggleMenu(): void {
    if (this.menuOpen()) {
      this.closeMenu();
      return;
    }
    this.menuOpen.set(true);
    afterNextRender(() => this.nav().nativeElement.querySelector<HTMLElement>('a')?.focus(), { injector: this.injector });
  }

  /** Esc or backdrop: close and give focus back to the menu button. */
  @HostListener('document:keydown.escape')
  closeMenu(): void {
    if (!this.menuOpen()) return;
    this.menuOpen.set(false);
    this.menuBtn().nativeElement.focus();
  }

  signOut(): void {
    this.platform.clear();
    void this.router.navigate(['/platform/login']);
  }
}
