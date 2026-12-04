import { Location } from '@angular/common';
import { Injectable, inject } from '@angular/core';
import { Router } from '@angular/router';
import type { PrintDocType, PrintFormat } from './print.models';

export interface PrintLaunchOptions {
  /** Omitted = the branch default format for the document type (the print page resolves it from `options()`). */
  format?: PrintFormat;
  copies?: number;
  /** true = the page runs a logged print and opens the browser print dialog once rendered. */
  autoprint?: boolean;
}

/** Opens the shell-less print route in a new tab (PD-D6). Never throws: a print failure must not affect the caller (AC19). */
@Injectable({ providedIn: 'root' })
export class PrintLauncher {
  private readonly router = inject(Router);
  private readonly location = inject(Location);

  url(docType: PrintDocType, id: string, o: PrintLaunchOptions = {}): string {
    const queryParams: Record<string, string> = {};
    if (o.format) queryParams['format'] = o.format;
    if (o.copies) queryParams['copies'] = String(o.copies);
    if (o.autoprint) queryParams['autoprint'] = '1';
    const tree = this.router.createUrlTree(['/print', docType, id], { queryParams });
    return this.location.prepareExternalUrl(this.router.serializeUrl(tree));
  }

  /**
   * Opens an empty tab now, while the cashier's click is still the active user gesture, so popup blockers allow it.
   * Point it at the bill later with `open(..., reserved)`; null when the browser blocked it.
   */
  reserve(): Window | null {
    try {
      return window.open('about:blank', '_blank');
    } catch {
      return null;
    }
  }

  /** Closes a reserved tab that is no longer needed (e.g. the save failed). */
  release(reserved: Window | null): void {
    try {
      if (reserved && !reserved.closed) reserved.close();
    } catch {
      /* nothing to undo */
    }
  }

  /** False when the browser blocked the new tab (or opening failed). Uses `reserved` when it is still open. */
  open(docType: PrintDocType, id: string, o: PrintLaunchOptions = {}, reserved: Window | null = null): boolean {
    try {
      const url = this.url(docType, id, o);
      if (reserved && !reserved.closed) {
        reserved.location.href = url;
        return true;
      }
      return !!window.open(url, '_blank');
    } catch {
      return false;
    }
  }
}
