import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, effect, inject, input, model, signal, untracked } from '@angular/core';
import type { AbstractControl } from '@angular/forms';
import { TimeoutError, type Subscription } from 'rxjs';
import { AiAssistTracker } from '../ai-assist-tracker';
import { AiCapabilitiesService } from '../ai-capabilities.service';
import { AI_ASSIST_MODES, AI_MODE_LABELS, type AiAssistField, type AiAssistMode } from '../ai.models';
import { AiService } from '../ai.service';

type Phase = 'idle' | 'menu' | 'loading' | 'preview';

const WARNING_TEXT: Record<string, string> = {
  numbers_changed: 'The numbers in the suggestion differ from your text. Check them before accepting.',
  exceeds_max_length: 'The suggestion is longer than this field allows.',
};
const LANGUAGES = new Set(['en', 'ml', 'ml-Latn']);

export const AI_LIMIT_MESSAGE = 'AI limit reached, try later.';
export const AI_UNAVAILABLE_MESSAGE = 'AI is unavailable right now. Your text is unchanged.';

/**
 * ✨ Improve button for one free-text field. Bind EITHER `[control]` (reactive form) OR `[(value)]` (signal-based dialogs).
 * Hidden unless AI text assist is available. A pending suggestion never touches the field; only Accept does.
 *
 * ```html
 * <ui-ai-assist field="reason" [control]="form.controls.reason" [maxLength]="500" />
 * ```
 * The host form provides `AiAssistTracker` and sends `tracker.fields()` as `aiAssistedFields` on save.
 */
@Component({
  selector: 'ui-ai-assist',
  standalone: true,
  templateUrl: './ai-assist.html',
  styleUrl: './ai-assist.scss',
})
export class UiAiAssist {
  private readonly api = inject(AiService);
  private readonly caps = inject(AiCapabilitiesService);
  private readonly tracker = inject(AiAssistTracker, { optional: true });
  private readonly destroyRef = inject(DestroyRef);

  /** The DTO property the text is saved in. */
  readonly field = input.required<AiAssistField>();
  readonly control = input<AbstractControl<string | null> | null>(null);
  readonly value = model<string>('');
  /** Max length of the target field, sent so the server can warn when a suggestion exceeds it. */
  readonly maxLength = input<number | null>(null);
  /** Restricts the offered modes (default: all the server offers). */
  readonly modes = input<readonly AiAssistMode[] | null>(null);

  readonly phase = signal<Phase>('idle');
  readonly suggestion = signal('');
  readonly changed = signal(true);
  readonly warnings = signal<readonly string[]>([]);
  readonly error = signal<string | null>(null);
  readonly activeMode = signal<AiAssistMode>('CorrectEnglish');
  /** Wording before the first accepted suggestion; Revert restores it. */
  readonly revertText = signal<string | null>(null);

  private readonly tick = signal(0);
  private requestText = '';
  private detectedLanguage: string | null = null;
  private sub: Subscription | null = null;

  readonly visible = this.caps.textAssist;
  readonly text = computed(() => {
    this.tick();
    const c = this.control();
    return c ? (c.value ?? '') : this.value();
  });
  readonly controlDisabled = computed(() => {
    this.tick();
    return this.control()?.disabled ?? false;
  });
  readonly overLimit = computed(() => this.caps.maxInputLength() > 0 && this.text().length > this.caps.maxInputLength());
  readonly canImprove = computed(() => this.text().trim() !== '' && !this.overLimit() && !this.controlDisabled() && this.phase() !== 'loading');
  readonly hint = computed(() => {
    if (this.controlDisabled()) return 'The field is read-only.';
    if (this.text().trim() === '') return 'Type some text first.';
    if (this.overLimit()) return `Too long for AI assist (max ${this.caps.maxInputLength()} characters).`;
    return 'Improve with AI';
  });
  readonly availableModes = computed(() => {
    const allowed = this.modes();
    const offered = this.caps.modes();
    return AI_ASSIST_MODES.filter((m) => offered.includes(m) && (!allowed || allowed.includes(m)));
  });
  readonly showRevert = computed(() => this.revertText() !== null && (this.tracker ? this.tracker.has(this.field()) : true));
  readonly modeLabels = AI_MODE_LABELS;

  constructor() {
    this.caps.ensureLoaded();
    // Keep `text`/`controlDisabled` in step with a reactive control.
    effect((onCleanup) => {
      const c = this.control();
      if (!c) return;
      const s = c.valueChanges.subscribe(() => this.tick.update((n) => n + 1));
      const s2 = c.statusChanges.subscribe(() => this.tick.update((n) => n + 1));
      onCleanup(() => {
        s.unsubscribe();
        s2.unsubscribe();
      });
    });
    // The text changed while a suggestion was pending: it no longer matches, drop it.
    effect(() => {
      const current = this.text();
      untracked(() => {
        if ((this.phase() === 'preview' || this.phase() === 'loading') && current !== this.requestText) this.cancel();
      });
    });
    // The user can no longer use AI (context change, switched off): close any open UI.
    effect(() => {
      if (!this.visible()) untracked(() => this.cancel());
    });
    // The marker was dropped elsewhere (cancel, save): the stored revert text is stale.
    effect(() => {
      const t = this.tracker;
      if (t && !t.markedFields().includes(this.field())) untracked(() => this.revertText.set(null));
    });
    this.destroyRef.onDestroy(() => this.sub?.unsubscribe());
  }

  toggleMenu(): void {
    if (!this.canImprove() && this.phase() !== 'menu') return;
    this.error.set(null);
    this.phase.set(this.phase() === 'menu' ? 'idle' : 'menu');
  }

  run(mode: AiAssistMode): void {
    if (!this.canImprove()) return;
    this.error.set(null);
    this.activeMode.set(mode);
    this.requestText = this.text();
    this.phase.set('loading');
    this.sub?.unsubscribe();
    this.sub = this.api.improve({ text: this.requestText, mode, maxLength: this.maxLength() }).subscribe({
      next: (r) => {
        this.suggestion.set(r.suggestion);
        this.changed.set(r.changed && r.suggestion !== this.requestText);
        this.warnings.set(r.warnings ?? []);
        this.detectedLanguage = r.detectedLanguage && LANGUAGES.has(r.detectedLanguage) ? r.detectedLanguage : null;
        this.phase.set('preview');
      },
      error: (err: unknown) => {
        this.phase.set('idle');
        this.error.set(this.messageFor(err));
        if (err instanceof HttpErrorResponse && err.status === 503) {
          const code = (err.error as { code?: string } | null)?.code;
          if (code === 'ai_disabled' || code === 'ai_not_configured') this.caps.invalidate();
        }
      },
    });
  }

  accept(): void {
    if (this.phase() !== 'preview' || !this.changed()) return;
    if (this.controlDisabled()) {
      this.close();
      return;
    }
    const before = this.text();
    // Without a live marker the old revert target is stale: the current text becomes the new one.
    if (this.revertText() === null || (this.tracker && !this.tracker.has(this.field()))) this.revertText.set(before);
    this.setText(this.suggestion());
    this.tracker?.mark(this.field(), this.activeMode(), this.detectedLanguage);
    this.close();
  }

  /** "Keep original": closes the preview; the field was never touched. */
  keepOriginal(): void {
    this.close();
  }

  revert(): void {
    const original = this.revertText();
    if (original === null) return;
    this.setText(original);
    this.revertText.set(null);
    this.tracker?.unmark(this.field());
  }

  cancel(): void {
    this.sub?.unsubscribe();
    this.close();
  }

  warningText(code: string): string {
    return WARNING_TEXT[code] ?? code;
  }

  private close(): void {
    this.phase.set('idle');
    this.suggestion.set('');
    this.warnings.set([]);
  }

  private setText(text: string): void {
    const c = this.control();
    if (c) {
      c.setValue(text);
      c.markAsDirty();
    } else {
      this.value.set(text);
    }
    this.requestText = text;
  }

  private messageFor(err: unknown): string {
    if (err instanceof HttpErrorResponse) {
      const code = (err.error as { code?: string } | null)?.code;
      if (code === 'ai_monthly_cap_reached') return "This month's AI limit is reached.";
      if (code === 'ai_rate_limited') return 'Too many AI requests, try again in a minute.';
      if (code === 'ai_timeout') return 'AI took too long. Your text is unchanged.';
      if (err.status === 429) return AI_LIMIT_MESSAGE;
      if (err.status === 403) return 'You do not have permission to use AI assist.';
      if (err.status === 400) return 'This text cannot be improved. Check its length and try again.';
    }
    if (err instanceof TimeoutError) return AI_UNAVAILABLE_MESSAGE;
    return AI_UNAVAILABLE_MESSAGE;
  }
}
