import { Injectable, computed, signal } from '@angular/core';
import type { AiAssistField, AiAssistMode, AiAssistedFieldRequest } from './ai.models';

/**
 * Remembers which fields of ONE form hold an accepted AI suggestion (provide it in the form component's `providers`).
 * Send `fields()` as `aiAssistedFields` on save and call `reset()` after a successful save. G-API5: a marker stays after later
 * edits until the user reverts it.
 */
@Injectable()
export class AiAssistTracker {
  private readonly marks = signal<readonly AiAssistedFieldRequest[]>([]);

  readonly count = computed(() => this.marks().length);

  mark(field: AiAssistField, mode: AiAssistMode, language?: string | null): void {
    const entry: AiAssistedFieldRequest = { field, mode, ...(language ? { language } : {}) };
    this.marks.update((m) => [...m.filter((x) => x.field !== field), entry]);
  }

  unmark(field: AiAssistField): void {
    this.marks.update((m) => m.filter((x) => x.field !== field));
  }

  has(field: AiAssistField): boolean {
    return this.marks().some((x) => x.field === field);
  }

  fields(): AiAssistedFieldRequest[] {
    return [...this.marks()];
  }

  /** Markers to send on save: only fields that are marked AND whose saved value is non-blank, optionally restricted to `only`. */
  fieldsFor(values: Partial<Record<AiAssistField, string | null | undefined>>, only?: AiAssistField[]): AiAssistedFieldRequest[] {
    return this.marks().filter((m) => (!only || only.includes(m.field)) && (values[m.field] ?? '').trim() !== '');
  }

  /** The tracked field names (reactive). */
  readonly markedFields = computed(() => this.marks().map((m) => m.field));

  reset(): void {
    this.marks.set([]);
  }
}
