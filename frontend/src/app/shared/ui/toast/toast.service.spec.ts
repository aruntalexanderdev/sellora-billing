import { TestBed } from '@angular/core/testing';
import { ToastService, splitRef } from './toast.service';

describe('ToastService kinds', () => {
  let toast: ToastService;
  beforeEach(() => {
    vi.useFakeTimers();
    toast = TestBed.inject(ToastService);
  });
  afterEach(() => vi.useRealTimers());

  it('defaults to a success confirmation and keeps show(text, ms) working', () => {
    toast.show('Saved.', 1000);
    expect(toast.messages()[0]).toMatchObject({ text: 'Saved.', kind: 'success' });
    vi.advanceTimersByTime(1001);
    expect(toast.messages()).toEqual([]);
  });

  it('errors stay longer than confirmations and split out the support reference', () => {
    toast.error('Could not save. (Ref: 0HN-9)');
    expect(toast.messages()[0]).toMatchObject({ kind: 'error', text: 'Could not save.', ref: '0HN-9' });
    vi.advanceTimersByTime(4000);
    expect(toast.messages().length).toBe(1);
    vi.advanceTimersByTime(4001);
    expect(toast.messages()).toEqual([]);
  });

  it('does not repeat the same message twice in a row and caps the stack', () => {
    toast.error('Down.');
    toast.error('Down.');
    expect(toast.messages().length).toBe(1);
    for (let i = 0; i < 6; i++) toast.warning(`w${i}`);
    expect(toast.messages().length).toBe(4);
    expect(toast.messages().at(-1)?.text).toBe('w5');
  });

  it('can be dismissed', () => {
    toast.info('Heads up.');
    toast.dismiss(toast.messages()[0].id);
    expect(toast.messages()).toEqual([]);
  });

  it('splitRef leaves text without a reference alone', () => {
    expect(splitRef('Plain.')).toEqual({ text: 'Plain.' });
  });
});
