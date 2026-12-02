import { Injectable, signal } from '@angular/core';

let nextId = 1;

export type ToastKind = 'success' | 'error' | 'warning' | 'info';

export interface ToastMessage {
  id: number;
  /** The message without the support reference. */
  text: string;
  kind: ToastKind;
  /** Server trace id for support ("Ref: …"), shown small under the message. */
  ref?: string;
}

export interface ToastOptions {
  kind?: ToastKind;
  durationMs?: number;
}

/** Errors stay long enough to read (and can be dismissed); confirmations stay short. */
const DEFAULT_DURATION: Record<ToastKind, number> = { success: 3200, info: 4000, warning: 6000, error: 8000 };
/** At most this many toasts at once; the oldest goes first. */
const MAX_VISIBLE = 4;

/** "Message text (Ref: 0HN…)" as produced by problemMessage() → text + ref. */
export function splitRef(text: string): { text: string; ref?: string } {
  const match = /^(.*?)\s*\(Ref:\s*([^)]+)\)\s*$/s.exec(text);
  return match ? { text: match[1], ref: match[2].trim() } : { text };
}

@Injectable({ providedIn: 'root' })
export class ToastService {
  private readonly _messages = signal<ToastMessage[]>([]);
  readonly messages = this._messages.asReadonly();

  /** A confirmation (default) or, with `kind`, any other toast. */
  show(text: string, options: ToastOptions | number = {}): void {
    const opts = typeof options === 'number' ? { durationMs: options } : options;
    const kind = opts.kind ?? 'success';
    const parts = splitRef(text);
    // The same error twice in a row (e.g. several failed calls of one screen) shows once.
    const last = this._messages().at(-1);
    if (last && last.kind === kind && last.text === parts.text) return;
    const id = nextId++;
    this._messages.update((msgs) => [...msgs, { id, kind, ...parts }].slice(-MAX_VISIBLE));
    setTimeout(() => this.dismiss(id), opts.durationMs ?? DEFAULT_DURATION[kind]);
  }

  error(text: string, durationMs?: number): void {
    this.show(text, { kind: 'error', durationMs });
  }

  warning(text: string, durationMs?: number): void {
    this.show(text, { kind: 'warning', durationMs });
  }

  info(text: string, durationMs?: number): void {
    this.show(text, { kind: 'info', durationMs });
  }

  dismiss(id: number): void {
    this._messages.update((msgs) => msgs.filter((m) => m.id !== id));
  }
}
