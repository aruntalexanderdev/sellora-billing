import { AiAssistTracker } from './ai-assist-tracker';

describe('AiAssistTracker', () => {
  it('starts empty', () => {
    const t = new AiAssistTracker();
    expect(t.count()).toBe(0);
    expect(t.fields()).toEqual([]);
    expect(t.has('reason')).toBe(false);
  });

  it('mark records field, mode and an optional language', () => {
    const t = new AiAssistTracker();
    t.mark('reason', 'CorrectEnglish');
    t.mark('notes', 'TranslateToEnglish', 'ml');
    expect(t.count()).toBe(2);
    expect(t.fields()).toEqual([
      { field: 'reason', mode: 'CorrectEnglish' },
      { field: 'notes', mode: 'TranslateToEnglish', language: 'ml' },
    ]);
    expect(t.has('notes')).toBe(true);
  });

  it('mark twice on the same field keeps one entry with the latest mode', () => {
    const t = new AiAssistTracker();
    t.mark('reason', 'CorrectEnglish');
    t.mark('reason', 'Shorter');
    expect(t.count()).toBe(1);
    expect(t.fields()).toEqual([{ field: 'reason', mode: 'Shorter' }]);
  });

  it('unmark removes only that field and ignores unknown fields', () => {
    const t = new AiAssistTracker();
    t.mark('reason', 'Shorter');
    t.mark('notes', 'Shorter');
    t.unmark('reason');
    t.unmark('reason');
    expect(t.fields().map((f) => f.field)).toEqual(['notes']);
  });

  it('reset clears all markers', () => {
    const t = new AiAssistTracker();
    t.mark('reason', 'Shorter');
    t.reset();
    expect(t.count()).toBe(0);
    expect(t.fields()).toEqual([]);
  });

  it('fields returns a copy that cannot corrupt the tracker', () => {
    const t = new AiAssistTracker();
    t.mark('reason', 'Shorter');
    t.fields().pop();
    expect(t.count()).toBe(1);
  });
});
