import { Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import { ContextService } from '../../core/context/context.service';
import type { AiAssistMode, AiCapabilities } from './ai.models';
import { AiService } from './ai.service';

/**
 * What AI assist may do for the current user/company. Loaded lazily on first `ensureLoaded()`, reloaded when the company context
 * changes and on `invalidate()` (after the AI settings are saved). Fails closed: any error means "no AI".
 */
@Injectable({ providedIn: 'root' })
export class AiCapabilitiesService {
  private readonly api = inject(AiService);
  private readonly context = inject(ContextService);

  private readonly _capabilities = signal<AiCapabilities | null>(null);
  private readonly _loading = signal(false);
  private requested = false;
  private seq = 0;
  private seenVersion: unknown = undefined;

  readonly capabilities = this._capabilities.asReadonly();
  readonly loading = this._loading.asReadonly();
  readonly textAssist = computed(() => this._capabilities()?.textAssist === true);
  readonly modes = computed<AiAssistMode[]>(() => this._capabilities()?.modes ?? []);
  readonly maxInputLength = computed(() => this._capabilities()?.maxInputLength ?? 0);
  readonly unavailableReason = computed(() => this._capabilities()?.unavailableReason ?? null);

  constructor() {
    effect(() => {
      const version = this.context.contextVersion();
      untracked(() => {
        // The first run only records the version: a load started by ensureLoaded() is already for this context.
        if (this.seenVersion === undefined) { this.seenVersion = version; return; }
        if (version === this.seenVersion) return;
        this.seenVersion = version;
        // Company/branch/session changed: drop the old answer (fail closed) and refetch only if someone asked for it.
        this._capabilities.set(null);
        if (this.requested) this.load();
      });
    });
  }

  /** Starts the first load; later calls are no-ops. */
  ensureLoaded(): void {
    if (this.requested) return;
    this.requested = true;
    this.load();
  }

  /** Drops the cached answer and reloads (call after changing AI settings). */
  invalidate(): void {
    this._capabilities.set(null);
    this.requested = true;
    this.load();
  }

  private load(): void {
    const mine = ++this.seq;
    this._loading.set(true);
    this.api.capabilities().subscribe({
      next: (c) => {
        if (mine !== this.seq) return;
        this._capabilities.set(c);
        this._loading.set(false);
      },
      error: () => {
        if (mine !== this.seq) return;
        this._capabilities.set(null);
        this._loading.set(false);
      },
    });
  }
}
